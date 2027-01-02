using System.Text;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.States;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The state Lembos keeps, as Terraform's backend reaches it: with the access an instance step group was handed, at its
/// address alone, written only by a group that may apply and holds the lock (ADR012).
/// </summary>
[TestClass]
public class StateCommandsTests
{
    private const string Lineage = "8f9b2c1e-1d7e-4c8a-9a51-3c2e6b7d9f10";

    private OrchestratorDatabase _database = null!;
    private readonly StateAccessTokenIssuer _tokens = new(new EphemeralDataProtectionProvider());
    private readonly KeptObjects _objects = new();

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: the token is the whole of the authority Terraform presents; one that reached another subject's state would
    // let a group read, or overwrite, the record of what somebody else built.
    [TestMethod]
    public async Task AccessIssuedToAGroup_ReachesItsAddress_AndNoOther()
    {
        // Given
        var (step, address) = await GroupAsync();
        var access = await IssueAsync(step);

        // When
        var elsewhere = () => ReadAsync($"{Guid.NewGuid():N}/eu/{Guid.NewGuid():N}", access.Password);

        // Then
        Assert.AreEqual(address, access.Address);
        Assert.IsTrue(access.MayWrite);
        Assert.IsNull(await ReadAsync(access.Address, access.Password));
        Assert.IsFalse((await Assert.ThrowsExactlyAsync<StateAccessRefusedException>(elsewhere)).Unrecognised);
    }

    // Why: a draft version's preview only plans. It reads and locks its state like any plan. Writing the state
    // would change the record of what is deployed although nothing was built.
    [TestMethod]
    public async Task APreview_ReadsAndLocksItsState_AndNeverWritesIt()
    {
        // Given
        var (step, address) = await GroupAsync(preview: true);

        // When
        var access = await IssueAsync(step);

        // Then
        Assert.AreEqual(address, access.Address);
        Assert.IsFalse(access.MayWrite);
        Assert.IsNull(await ReadAsync(access.Address, access.Password));
        Assert.IsTrue((await LockAsync(access, "plan-1")).Acquired);
        var write = () => WriteAsync(access, "plan-1", 1);
        Assert.IsFalse((await Assert.ThrowsExactlyAsync<StateAccessRefusedException>(write)).Unrecognised);
    }

    // Why: a token this platform never issued — or one past its time — is no access at all, and Terraform must be told
    // it needs signing in rather than that it was refused.
    [TestMethod]
    public async Task ATokenNotIssuedHere_IsUnrecognised()
    {
        var (_, address) = await GroupAsync();

        var refused = await Assert.ThrowsExactlyAsync<StateAccessRefusedException>(() => ReadAsync(address, "not-a-token"));

        Assert.IsTrue(refused.Unrecognised);
    }

    [TestMethod]
    public async Task AGroupKeepingItsStateInATarget_IsIssuedNoAccess()
    {
        var (step, _) = await GroupAsync(state: new S3State(TargetKey.Parse("aws")));

        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => IssueAsync(step));
    }

    // Why: this is the backend's whole life: lock, write, read back what was written, release — and a second lock told
    // who holds the first rather than writing beside it.
    [TestMethod]
    public async Task ALockedWrite_IsReadBack_AndASecondLockIsToldWhoHoldsIt()
    {
        // Given
        var (step, _) = await GroupAsync();
        var access = await IssueAsync(step);

        // When
        var locked = await LockAsync(access, "lock-1");
        await WriteAsync(access, "lock-1", serial: 1);
        var again = await LockAsync(access, "lock-2");
        var read = await ReadAsync(access.Address, access.Password);
        await UnlockAsync(access, "lock-1");

        // Then
        Assert.IsTrue(locked.Acquired);
        Assert.IsFalse(again.Acquired);
        Assert.Contains("lock-1", again.HolderInfo);
        Assert.AreEqual(State(1), Encoding.UTF8.GetString(read!));

        await using var reading = _database.NewContext();
        var file = await new StateFileRepository(reading).GetByAddressAsync(access.Address);
        Assert.IsNull(file!.Lock);
        Assert.AreEqual(1, file.Latest!.Serial);
        Assert.IsTrue(file.HoldsNothing);
    }

    // Why: a state that does not say its serial and lineage cannot be checked against what is kept, and would replace
    // it unchecked.
    [TestMethod]
    public async Task AWriteThatIsNotTerraformsState_IsRefused()
    {
        var (step, _) = await GroupAsync();
        var access = await IssueAsync(step);
        await LockAsync(access, "lock-1");

        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(
            context => new WriteStateCommandHandler(
                    new StateFileRepository(context), AccessChecks(context), _objects,
                    NullLogger<WriteStateCommandHandler>.Instance)
                .Handle(new WriteStateCommand(access.Address, access.Password, "lock-1", "{}"u8.ToArray()), CancellationToken.None)
                .AsTask()));
    }

    // Why: a teardown waits out no grace where a state records no resources. Data sources are only read, so they do not
    // count; and a state in a shape this does not know must read as unknown, never as empty.
    [TestMethod]
    [DataRow("""{"resources":[]}""", 0)]
    [DataRow("""{"resources":[{"mode":"data","instances":[{}]}]}""", 0)]
    [DataRow("""{"resources":[{"mode":"managed","instances":[{},{}]},{"mode":"data","instances":[{}]},{"mode":"managed","instances":[{}]}]}""", 3)]
    [DataRow("""{"resources":[{"mode":"managed"}]}""", null)]
    [DataRow("""{"modules":[]}""", null)]
    public void AStatesResources_AreCounted_WithoutItsDataSources(string state, int? expected) =>
        Assert.AreEqual(expected, StateRequestReader.CountResources(Encoding.UTF8.GetBytes(state)));

    // Why: work that ended without releasing its lock leaves all work after it refused; releasing it is somebody's
    // act, and refused where nothing is kept.
    [TestMethod]
    public async Task AForceUnlock_ReleasesTheLock_WhoeverHoldsIt()
    {
        // Given
        var (step, _) = await GroupAsync();
        var access = await IssueAsync(step);
        await LockAsync(access, "lock-1");
        var (admin, _) = TestData.SeedPrincipals(_database.Context, "-unlock");
        await _database.Context.SaveChangesAsync();

        // When
        await SendAsync(context => new ForceUnlockStateCommandHandler(new StateFileRepository(context), new TestPrincipal(admin.Id))
            .Handle(new ForceUnlockStateCommand(access.Address), CancellationToken.None).AsTask());

        // Then
        await using var reading = _database.NewContext();
        Assert.IsNull((await new StateFileRepository(reading).GetByAddressAsync(access.Address))!.Lock);
    }

    // ── Helpers ──

    private static string State(long serial) => $$"""{"version":4,"serial":{{serial}},"lineage":"{{Lineage}}","resources":[]}""";

    /// <summary>
    /// A provision step group for a slot whose first step chose where its state is kept, the step after it, and the
    /// state's address.
    /// </summary>
    private async Task<(WorkflowStepRef Step, string Address)> GroupAsync(bool preview = false, TerraformState? state = null)
    {
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var instance = EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7());
        var address = StateAddressResolver.AddressOf(InstanceType.Slot, environment.Id, "eu", instance.Id);

        var blueprintVersion = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());
        InstanceWorkflow provision = preview
            ? DraftVersionPreviewWorkflow.For(
                environment,
                [
                    new PreviewStepGroup(
                        InstanceType.Slot, instance, environment, "eu", BlueprintToolType.Terraform, blueprintVersion,
                        EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()))
                ],
                "sha256:draft",
                createdById: null)
            : ProvisionWorkflow.For(
                environment,
                [
                    new ProvisionStepGroup(
                        InstanceType.Slot, instance, environment, "eu", BlueprintToolType.Terraform, blueprintVersion, null, null)
                ],
                createdById: null);
        var execution = new GroupExecution(provision, provision.LatestAttempt!, provision.InstanceStepGroups.Single(), createdById: null);

        // An apply's group comes after its gate; this one has passed it.
        execution.Reach(null);
        execution.CompleteStep(
            InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(null, new TerraformContext(state ?? TerraformState.Platform, address)),
            null);

        await using var context = _database.NewContext();
        context.Workflows.Add(provision);
        context.GroupExecutions.Add(execution);
        await context.SaveChangesAsync();

        return (new WorkflowStepRef(execution.Id, InstanceWorkflow.Keys.Init), address);
    }

    private async Task<IssuedStateAccess> IssueAsync(WorkflowStepRef step)
    {
        await using var context = _database.NewContext();

        return await new IssueStateAccessCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), _tokens)
            .Handle(new IssueStateAccessCommand(step), CancellationToken.None);
    }

    private async Task<byte[]?> ReadAsync(string address, string token)
    {
        await using var context = _database.NewContext();

        return await new ReadStateQueryHandler(new StateFileRepository(context), AccessChecks(context), _objects)
            .Handle(new ReadStateQuery(address, token), CancellationToken.None);
    }

    private async Task<StateLockOutcome> LockAsync(IssuedStateAccess access, string lockId)
    {
        StateLockOutcome? outcome = null;

        await SendAsync(async context => outcome = await new LockStateCommandHandler(
                new StateFileRepository(context), AccessChecks(context))
            .Handle(new LockStateCommand(access.Address, access.Password, $$"""{"ID":"{{lockId}}","Operation":"OperationTypeApply"}"""),
                CancellationToken.None));

        return outcome!;
    }

    private Task WriteAsync(IssuedStateAccess access, string lockId, long serial) =>
        SendAsync(context => new WriteStateCommandHandler(
                new StateFileRepository(context), AccessChecks(context), _objects,
                NullLogger<WriteStateCommandHandler>.Instance)
            .Handle(new WriteStateCommand(access.Address, access.Password, lockId, Encoding.UTF8.GetBytes(State(serial))),
                CancellationToken.None)
            .AsTask());

    private Task UnlockAsync(IssuedStateAccess access, string lockId) =>
        SendAsync(context => new UnlockStateCommandHandler(new StateFileRepository(context), AccessChecks(context))
            .Handle(new UnlockStateCommand(access.Address, access.Password, $$"""{"ID":"{{lockId}}"}"""), CancellationToken.None)
            .AsTask());

    private StateAccessChecks AccessChecks(OrchestratorDbContext context) =>
        new(_tokens, new GroupExecutionRepository(context), new WorkflowRepository(context));

    /// <summary>One request, committed as the pipeline commits it.</summary>
    private async Task SendAsync(Func<OrchestratorDbContext, Task> handle)
    {
        await using var context = _database.NewContext();
        await handle(context);
        await context.SaveChangesAsync();
    }

    /// <summary>The store, in memory: a version's bytes by the key it was kept under.</summary>
    private sealed class KeptObjects : IStateObjectStore
    {
        private readonly Dictionary<string, byte[]> _kept = [];

        public Task<string> PutAsync(Guid stateFileId, byte[] content, CancellationToken ct = default)
        {
            var key = $"file::states/{stateFileId:N}/{Guid.CreateVersion7():N}";
            _kept[key] = content;
            return Task.FromResult(key);
        }

        public Task<byte[]?> GetAsync(string objectKey, CancellationToken ct = default) =>
            Task.FromResult(_kept.GetValueOrDefault(objectKey));

        public Task DeleteAsync(string objectKey, CancellationToken ct = default)
        {
            _kept.Remove(objectKey);
            return Task.CompletedTask;
        }
    }
}
