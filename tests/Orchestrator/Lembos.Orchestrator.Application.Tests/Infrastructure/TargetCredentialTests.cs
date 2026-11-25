using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// An execution target names the credential it authenticates with (ADR011): one its owner's group or an ancestor owns,
/// registered with it or chosen, and the credential's changes reach every target that names it — a rotation checks
/// them, a removal or a move that would strand one is refused, and each session is audited on both.
/// </summary>
[TestClass]
public class TargetCredentialTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private sealed class Protector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new("ciphertext", ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) => new(Token: "secret");
    }

    /// <summary>Records what it was asked to issue with, and issues an empty session.</summary>
    private sealed class Broker : IExecutionTargetSessionBroker
    {
        public (ExecutionTarget Target, ExecutionTarget? Parent, Credential Credential)? Issued { get; private set; }

        public Task<ExecutionTargetSession> IssueAsync(
            ExecutionTarget target,
            ExecutionTarget? parent,
            Credential credential,
            TimeSpan requestedLifetime,
            CancellationToken ct = default)
        {
            Issued = (target, parent, credential);
            return Task.FromResult<ExecutionTargetSession>(
                new AwsSession(null, null, null, false, DateTimeOffset.UtcNow.Add(requestedLifetime)));
        }

        public Task<ExecutionTargetSession> IssueForCredentialAsync(
            Credential credential,
            TimeSpan requestedLifetime,
            CancellationToken ct = default) =>
            Task.FromResult<ExecutionTargetSession>(
                new AwsSession(null, null, null, false, DateTimeOffset.UtcNow.Add(requestedLifetime)));
    }

    private static readonly Protector Protection = new();

    private (Guid ActorId, Group Parent, Group Child, Group Sibling) SeedGroups()
    {
        var (actor, parent) = TestData.SeedPrincipals(_database.Context);
        var child = new Group("runtime", parentGroupId: parent.Id);
        var sibling = new Group("elsewhere");
        _database.Context.Groups.AddRange(child, sibling);
        _database.Context.SaveChanges();
        return (actor.Id, parent, child, sibling);
    }

    private Credential AddCredential(Guid ownerId, Guid actorId, string name = "aws-keys")
    {
        var credential = TestData.TargetCredential(ownerId, actorId, name: name);
        _database.Context.Credentials.Add(credential);
        _database.Context.SaveChanges();
        return credential;
    }

    private ExecutionTarget AddTarget(Guid ownerId, Guid actorId, Credential credential, string name = "aws-prod")
    {
        var target = ExecutionTarget.Register(
            QualifiedName.Default(name),
            new AwsAccountConnection("000000000001"),
            credential, [ownerId, .. Ancestors(ownerId)],
            ownerId,
            null,
            null,
            stateStore: null,
            actorId);

        // Answered, so a later request to check it is visible as one.
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);
        _database.Context.ExecutionTargets.Add(target);
        _database.Context.SaveChanges();
        return target;
    }

    private IEnumerable<Guid> Ancestors(Guid groupId) =>
        new GroupRepository(_database.Context).GetAncestorIdsAsync(groupId).GetAwaiter().GetResult();

    private RegisterExecutionTargetCommandHandler Register(Guid actorId, params Permission[] permissions) =>
        new(new ExecutionTargetRepository(_database.Context),
            new CredentialRepository(_database.Context),
            Protection,
            new GroupRepository(_database.Context),
            new TestPrincipal(actorId) { Permissions = permissions },
            new TestOwnershipGuard());

    private static RegisterExecutionTargetCommand RegisterCommand(
        Guid ownerId, Guid? credentialId = null, NewCredentialInput? newCredential = null, string? partition = null) =>
        new("platform/aws-prod", ownerId,
            new ExecutionTargetConnectionInput(AwsAccount: new AwsAccountConnectionInput("000000000001", partition)),
            new TargetCredentialInput(credentialId, newCredential));

    private static NewCredentialInput Ambient() => new("platform/keys", new CredentialInput(AwsAmbient: new AwsAmbientInput()));

    // ── Naming one ──

    // Why: one sheet registers both, so a refused target must not leave a credential behind — one command (ADR017).
    [TestMethod]
    public async Task RegisteringWithANewCredential_RegistersBothOwnedByTheTargetsOwner()
    {
        // Given
        var (actorId, _, child, _) = SeedGroups();

        // When
        var id = await Register(actorId, Permission.InfrastructureCredentialsWrite).Handle(
            RegisterCommand(child.Id, newCredential: new NewCredentialInput(
                "platform/deployer", new CredentialInput(AwsRole: new AwsRoleInput("arn:aws:iam::123456789012:role/deployer")))),
            default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        var credential = await read.Credentials.SingleAsync();
        var target = await read.ExecutionTargets.SingleAsync(each => each.Id == id);
        Assert.AreEqual(child.Id, credential.OwnerId);
        Assert.IsNull(Assert.IsInstanceOfType<PortalOrigin>(credential.Origin).Secret);
        Assert.AreEqual(credential.Id, target.Registered!.CredentialId);
        Assert.AreEqual(CredentialMethod.AwsAssumeRole, target.Method);
    }

    // Why: the command's own permission is the targets'; registering a credential with it is a second power.
    [TestMethod]
    public async Task RegisteringWithANewCredential_WithoutTheCredentialsWritePermission_IsForbidden()
    {
        // Given
        var (actorId, _, child, _) = SeedGroups();

        // When
        var register = async () => await Register(actorId).Handle(
            RegisterCommand(child.Id, newCredential: Ambient()), default);

        // Then
        await Assert.ThrowsExactlyAsync<ForbiddenException>(register);
    }

    // Why: a credential registered with a target is issued where the target is unless it says otherwise; one left in
    // the commercial partition would be refused by the GovCloud account it was registered for.
    [TestMethod]
    public async Task RegisteringWithANewCredential_IssuesItInTheTargetsPartition()
    {
        // Given
        var (actorId, _, child, _) = SeedGroups();

        // When
        await Register(actorId, Permission.InfrastructureCredentialsWrite).Handle(
            RegisterCommand(child.Id, partition: "aws-us-gov", newCredential: new NewCredentialInput(
                "platform/gov-keys", new CredentialInput(AwsAccessKey: new AwsAccessKeyInput("AKIAEXAMPLE", "secret-key")))),
            default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.AreEqual("aws-us-gov", (await read.Credentials.SingleAsync()).Identity.CloudName);
    }

    // Why: a target is one type for its life. A connection of another type sent for it is another target, and taken it
    // would leave an account's entity holding a cluster's connection.
    [TestMethod]
    public async Task UpdatingAConnection_WithAnotherTypesMember_IsRefused()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var target = AddTarget(parent.Id, actorId, AddCredential(parent.Id, actorId));
        var handler = UpdateConnection(actorId);

        // When
        var update = async () => await handler.Handle(new UpdateExecutionTargetConnectionCommand(
            target.Id, new ExecutionTargetConnectionInput(
                KubernetesCluster: new KubernetesClusterConnectionInput("https://k8s.example.test:6443"))), default);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(update);
    }

    private UpdateExecutionTargetConnectionCommandHandler UpdateConnection(Guid actorId) =>
        new(new ExecutionTargetRepository(_database.Context), new WorkloadInstanceRepository(_database.Context),
            new EnvironmentInstanceRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard());

    // Why: the handler is what tells the target what stands on it. Asking with nothing, a target with a generated
    // cluster reached through it could be pointed at another account and leave the cluster behind.
    [TestMethod]
    public async Task PointingATargetAtAnotherAccount_WhileATargetIsGeneratedThroughIt_IsRefused()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var account = AddTarget(parent.Id, actorId, AddCredential(parent.Id, actorId));
        _database.Context.ExecutionTargets.Add(ExecutionTarget.Generate(
            QualifiedName.In("platform", "sandbox-kubernetes"), CredentialMethod.EksIamTokenExchange,
            new KubernetesClusterConnection("https://cluster.example.test", "Q0E=", "sandbox", eks: new EksCluster("sandbox", "eu-west-1")),
            account, EntityRef.To("environment", Guid.CreateVersion7()), Guid.CreateVersion7(), null, parent.Id, null, actorId));
        await _database.Context.SaveChangesAsync();

        // When
        var move = async () => await UpdateConnection(actorId).Handle(new UpdateExecutionTargetConnectionCommand(
            account.Id, new ExecutionTargetConnectionInput(AwsAccount: new AwsAccountConnectionInput("111111111111"))), default);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(move);
        Assert.Contains("platform/sandbox-kubernetes is reached through it", refusal.Message);
    }

    [TestMethod]
    public async Task RegisteringNamingACredentialAnAncestorOwns_NamesIt()
    {
        // Given
        var (actorId, parent, child, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);

        // When
        var id = await Register(actorId).Handle(RegisterCommand(child.Id, credential.Id), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.AreEqual(credential.Id, (await read.ExecutionTargets.SingleAsync(each => each.Id == id)).Registered!.CredentialId);
    }

    // Why: a credential's owner decides where its secret goes; another team's account key is not this team's to name.
    [TestMethod]
    public async Task RegisteringNamingACredentialASiblingOwns_IsRefused()
    {
        // Given
        var (actorId, _, child, sibling) = SeedGroups();
        var credential = AddCredential(sibling.Id, actorId);

        // When
        var register = async () => await Register(actorId).Handle(RegisterCommand(child.Id, credential.Id), default);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(register);
        Assert.Contains("does not reach this target's owner", refusal.Message);
    }

    [TestMethod]
    public async Task RegisteringWithBothACredentialAndANewOne_IsRefused()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);

        // When
        var register = async () => await Register(actorId, Permission.InfrastructureCredentialsWrite).Handle(
            RegisterCommand(parent.Id, credential.Id, Ambient()), default);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(register);
        Assert.Contains("one of the two", refusal.Message);
    }

    // Why: moved where its credential is not for, the target would be refused at its next session instead of here.
    [TestMethod]
    public async Task MovingATargetAboveItsCredentialsOwner_IsRefused()
    {
        // Given
        var (actorId, parent, child, _) = SeedGroups();
        var credential = AddCredential(child.Id, actorId);
        var target = AddTarget(child.Id, actorId, credential);

        var handler = new ChangeExecutionTargetOwnerCommandHandler(
            new ExecutionTargetRepository(_database.Context), new CredentialRepository(_database.Context),
            new GroupRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        var move = async () => await handler.Handle(new ChangeExecutionTargetOwnerCommand(target.Id, parent.Id), default);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(move);
    }

    // ── The credential's changes reach its targets ──

    [TestMethod]
    public async Task RotatingACredential_AsksEveryTargetInServiceThatNamesItToBeChecked()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        var production = AddTarget(parent.Id, actorId, credential, "aws-prod");
        var retired = AddTarget(parent.Id, actorId, credential, "aws-old");
        retired.Decommission(actorId);
        await _database.Context.SaveChangesAsync();

        var handler = new RotateCredentialCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context), Protection,
            new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        await handler.Handle(new RotateCredentialCommand(
            credential.Id, new CredentialInput(AwsAccessKey: new AwsAccessKeyInput("AKIAROTATED", "rotated"))), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.IsNotNull((await read.ExecutionTargets.SingleAsync(each => each.Id == production.Id)).CheckRequestedAt);
        Assert.IsNull((await read.ExecutionTargets.SingleAsync(each => each.Id == retired.Id)).CheckRequestedAt);
    }

    // Why: a credential no target names yet is still one somebody means to use; its issuer is asked all the same.
    [TestMethod]
    public async Task CheckingACredentialNoTargetNames_StillAsksItsIssuer()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        credential.RecordIdentityVerification(VerificationStatus.Reachable, "accepted", "ci", DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        var handler = new RequestCredentialCheckCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context),
            new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        await handler.Handle(new RequestCredentialCheckCommand(credential.Id), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.IsTrue((await read.Credentials.SingleAsync(each => each.Id == credential.Id)).IdentityCheck.IsCheckPending);
    }

    [TestMethod]
    public async Task CheckingACredential_ChecksTheTargetsThatNameIt()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        var target = AddTarget(parent.Id, actorId, credential);

        var handler = new RequestCredentialCheckCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context),
            new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        await handler.Handle(new RequestCredentialCheckCommand(credential.Id), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.IsNotNull((await read.ExecutionTargets.SingleAsync(each => each.Id == target.Id)).CheckRequestedAt);
    }

    // Why: nothing else would authenticate the target; it would be refused every session from then on.
    [TestMethod]
    public async Task RemovingACredentialATargetInServiceNames_IsRefusedNamingTheTarget()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        AddTarget(parent.Id, actorId, credential);

        var handler = new RemoveCredentialCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context),
            new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        var remove = async () => await handler.Handle(new RemoveCredentialCommand(credential.Id), default);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(remove);
        Assert.Contains("aws-prod", refusal.Message);
    }

    [TestMethod]
    public async Task MovingACredentialBelowATargetThatNamesIt_IsRefused()
    {
        // Given
        var (actorId, parent, child, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        AddTarget(parent.Id, actorId, credential);

        var handler = new ChangeCredentialOwnerCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context),
            new GroupRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        var move = async () => await handler.Handle(new ChangeCredentialOwnerCommand(credential.Id, child.Id), default);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(move);
        Assert.Contains("does not reach them", refusal.Message);
    }

    // ── Sessions ──

    // Why: "who used this account" is asked of the target, "where has this secret been" of the credential; a row on
    // only one of them leaves the other question unanswerable.
    [TestMethod]
    public async Task IssuingASession_IsAuditedOnTheTargetAndOnTheCredential()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        var target = AddTarget(parent.Id, actorId, credential);
        var broker = new Broker();
        var step = AddResolvedGroup(target);

        var handler = new IssueExecutionTargetSessionCommandHandler(
            new ExecutionTargetRepository(_database.Context),
            new CredentialRepository(_database.Context), new GroupRepository(_database.Context), broker,
            new AuditLogRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard(),
            WorkflowFixtures.CheckStepResolver(_database.Context));

        // When
        await handler.Handle(new IssueExecutionTargetSessionCommand(target.Id, step, Reason: $"group {step.GroupExecutionId}"), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var read = _database.NewContext();
        Assert.AreEqual(credential.Id, broker.Issued!.Value.Credential.Id);
        Assert.AreEqual(1, await read.AuditLog.CountAsync(entry =>
            entry.EntityId == target.Id && entry.EventName == "execution-target-session-issued"));
        Assert.AreEqual(1, await read.AuditLog.CountAsync(entry =>
            entry.EntityId == credential.Id && entry.EventName == "credential-issued"));
    }

    [TestMethod]
    public async Task IssuingASessionOnAGeneratedTarget_UsesItsParentsCredential()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        var account = AddTarget(parent.Id, actorId, credential);
        var cluster = ExecutionTarget.Generate(
            QualifiedName.Default("prod-kubernetes"),
            CredentialMethod.EksIamTokenExchange,
            new KubernetesClusterConnection(
                "https://cluster.example", "Q0E=", "orders", eks: new EksCluster("prod", "eu-north-1")),
            account,
            EntityRef.To("environment", Guid.CreateVersion7()),
            Guid.CreateVersion7(),
            "eu-north",
            parent.Id,
            null,
            actorId);
        _database.Context.ExecutionTargets.Add(cluster);
        await _database.Context.SaveChangesAsync();
        var broker = new Broker();
        var step = AddResolvedGroup(cluster);

        var handler = new IssueExecutionTargetSessionCommandHandler(
            new ExecutionTargetRepository(_database.Context),
            new CredentialRepository(_database.Context), new GroupRepository(_database.Context), broker,
            new AuditLogRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard(),
            WorkflowFixtures.CheckStepResolver(_database.Context));

        // When
        await handler.Handle(new IssueExecutionTargetSessionCommand(cluster.Id, step), default);

        // Then
        Assert.AreEqual(account.Id, broker.Issued!.Value.Parent!.Id);
        Assert.AreEqual(credential.Id, broker.Issued.Value.Credential.Id);
    }

    // Why: the permission says who may hold a session, and this says for what. A group that was resolved to one account
    // must not open a session on another, and a check's session must be for a step of a check of that target still
    // running — the misrouted activity this exists to stop would otherwise succeed.
    [TestMethod]
    public async Task ASession_IsOnlyForATargetItsGroupResolved_OrARunningCheckOfIt()
    {
        // Given
        var (actorId, parent, _, _) = SeedGroups();
        var credential = AddCredential(parent.Id, actorId);
        var recorded = AddTarget(parent.Id, actorId, credential);
        var other = AddTarget(parent.Id, actorId, credential, "other");
        var step = AddResolvedGroup(recorded);
        var broker = new Broker();

        var handler = new IssueExecutionTargetSessionCommandHandler(
            new ExecutionTargetRepository(_database.Context),
            new CredentialRepository(_database.Context), new GroupRepository(_database.Context), broker,
            new AuditLogRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard(),
            WorkflowFixtures.CheckStepResolver(_database.Context));

        // When
        var check = CheckConnectionWorkflow.For(other, actorId);
        var probe = WorkflowFixtures.Save(
            _database.Context, check, CheckConnectionWorkflow.GroupKeys.Target, CheckConnectionWorkflow.StepKeys.Probe);

        var elsewhere = () => handler.Handle(new IssueExecutionTargetSessionCommand(other.Id, step), default).AsTask();
        var ended = () => handler.Handle(new IssueExecutionTargetSessionCommand(other.Id, Step: probe), default).AsTask();

        await handler.Handle(new IssueExecutionTargetSessionCommand(other.Id, Reason: "check", Step: probe), default);

        // Then
        Assert.Contains("does not use", (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(elsewhere)).Message);
        Assert.AreEqual(other.Id, broker.Issued!.Value.Target.Id);

        check.EndAttempt(1, AttemptStatus.Succeeded, reason: null, endedById: null);
        await _database.Context.SaveChangesAsync();
        Assert.Contains("has ended", (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(ended)).Message);
    }

    /// <summary>
    /// A step of a running preview's group whose first step resolved <paramref name="target"/> as the one its tool runs
    /// against.
    /// </summary>
    private WorkflowStepRef AddResolvedGroup(ExecutionTarget target)
    {
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var instance = EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7());
        var provision = DraftVersionPreviewWorkflow.For(
            environment,
            [
                new PreviewStepGroup(
                    InstanceType.Slot, instance, environment, "default", BlueprintToolType.Terraform,
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                    EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()))
            ],
            "sha256:draft",
            createdById: null);
        var execution = new GroupExecution(provision, provision.LatestAttempt!, provision.InstanceStepGroups.Single(), createdById: null);
        execution.CompleteStep(
            InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(
                target.ToRef(),
                new TerraformContext(
                    TerraformState.Platform,
                    StateAddressResolver.AddressOf(InstanceType.Slot, environment.Id, "default", instance.Id))),
            null);

        _database.Context.Workflows.Add(provision);
        _database.Context.GroupExecutions.Add(execution);
        _database.Context.SaveChanges();
        return new WorkflowStepRef(execution.Id, InstanceWorkflow.Keys.Init);
    }

    // Why: the register sheet offers exactly what this answers. A type answered with a credential the target then
    // refused would offer a sheet that cannot succeed, and one answered with none is shown as not yet supported.
    [TestMethod]
    public async Task EachTargetType_IsAnsweredWithTheCredentialTypesItTakes()
    {
        // When
        var types = await new ListExecutionTargetTypesQueryHandler()
            .Handle(new ListExecutionTargetTypesQuery(), CancellationToken.None);

        // Then
        CollectionAssert.AreEquivalent(
            new[] { "AwsAccessKey", "AwsRole", "AwsAmbient" },
            types.Single(type => type.Type == ExecutionTargetType.AwsAccount).CredentialTypes.ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "KubeConfig", "KubeToken", "KubeClientCertificate" },
            types.Single(type => type.Type == ExecutionTargetType.KubernetesCluster).CredentialTypes.ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "AzureServicePrincipal", "AzureAmbient" },
            types.Single(type => type.Type == ExecutionTargetType.AzureSubscription).CredentialTypes.ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "GcpServiceAccountKey", "GcpImpersonation", "GcpAmbient" },
            types.Single(type => type.Type == ExecutionTargetType.GcpProject).CredentialTypes.ToArray());
    }

    // Why: the Portal keeps no copy of these rules. A blueprint's target generation offers each exchange with the
    // fields its target is given, and an environment's entry may pin a region only where the type takes one; answered
    // wrong here, a form would offer what the domain then refuses.
    [TestMethod]
    public async Task EachTargetType_IsAnsweredWithItsRules_AnExchangeWithItsParentAndTheFieldsItsTargetIsGiven()
    {
        // When
        var types = await new ListExecutionTargetTypesQueryHandler()
            .Handle(new ListExecutionTargetTypesQuery(), CancellationToken.None);

        // Then
        var account = types.Single(type => type.Type == ExecutionTargetType.AwsAccount);
        Assert.AreEqual("aws", account.Provider);
        Assert.IsTrue(account.TakesRegion);
        Assert.IsTrue(account.Methods.All(method => method.ExchangesFrom is null && method.GeneratedFields.Count == 0));

        var cluster = types.Single(type => type.Type == ExecutionTargetType.KubernetesCluster);
        Assert.IsFalse(cluster.TakesRegion);
        var exchanges = cluster.Methods.Where(method => method.ExchangesFrom is not null).ToDictionary(method => method.Method);
        Assert.AreEqual(ExecutionTargetType.AwsAccount, exchanges[CredentialMethod.EksIamTokenExchange].ExchangesFrom);
        Assert.Contains(ConnectionFields.Region, exchanges[CredentialMethod.EksIamTokenExchange].GeneratedFields);
        foreach (var aks in (CredentialMethod[])[CredentialMethod.AksEntraTokenExchange, CredentialMethod.AksAdminCredentialExchange])
        {
            Assert.AreEqual(ExecutionTargetType.AzureSubscription, exchanges[aks].ExchangesFrom);
            Assert.Contains(ConnectionFields.ResourceGroup, exchanges[aks].GeneratedFields);
            Assert.DoesNotContain(ConnectionFields.Region, exchanges[aks].GeneratedFields);
        }
        Assert.HasCount(3, exchanges);
    }
}
