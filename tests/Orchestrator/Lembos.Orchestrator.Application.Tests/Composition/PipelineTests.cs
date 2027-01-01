using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// The pipeline behaviors, running.
/// <para>
/// Until this file existed they never had. Every other test constructs a handler directly, which is the
/// right way to assert what a handler does and means validation, permission and the unit of work were all
/// bypassed — so a behavior registered in the wrong order, or one that never committed, would have
/// looked exactly like a green suite.
/// </para>
/// </summary>
[TestClass]
public class PipelineTests
{
    private OrchestratorServices _services = null!;

    [TestInitialize]
    public void Setup() => _services = new OrchestratorServices();

    [TestCleanup]
    public void Cleanup() => _services.Dispose();

    private Guid SeedPrincipal(params Permission[] permissions)
    {
        var (actor, owner) = TestData.SeedPrincipals(_services.Context);
        _services.Principal.As(actor.Id).WithPermissions(permissions);
        return owner.Id;
    }

    private static CreateBusinessDomainCommand NewDomainCommand(Guid ownerId, string name = "payments") =>
        new(name, ownerId, "BusinessArea");

    // Why: handlers only call repository.Add — nothing in a handler saves. If UnitOfWorkBehavior did not
    // commit, every command in the platform would silently do nothing while returning an id for a row that
    // was never written.
    [TestMethod]
    public async Task ACommandDispatchedThroughThePipeline_IsCommitted()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        var id = await _services.SendAsync<CreateBusinessDomainCommand, Guid>(NewDomainCommand(ownerId));

        Assert.IsTrue(await _services.Context.BusinessDomains.AnyAsync(domain => domain.Id == id));
    }

    // Why: the audit trail is written by the unit of work, not by a handler. Dispatching is the only way to
    // prove that override runs on the committing path.
    [TestMethod]
    public async Task ACommittedCommand_WritesItsAuditEntry()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        var id = await _services.SendAsync<CreateBusinessDomainCommand, Guid>(NewDomainCommand(ownerId));

        var entry = await _services.Context.AuditLog.SingleAsync(candidate => candidate.EntityId == id);

        Assert.AreEqual("business-domain", entry.EntityType);
        Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Payload));
    }

    // Why: the permission layer doing its job at the only point it exists — before a handler runs, and
    // therefore before anything is written.
    [TestMethod]
    public async Task ACommandWithoutItsPermission_IsRefusedBeforeTheHandlerRuns()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsRead);

        var exception = await Assert.ThrowsExactlyAsync<ForbiddenException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(NewDomainCommand(ownerId)));

        Assert.Contains("catalog:domains:write", exception.Message);
        Assert.AreEqual(0, await _services.Context.BusinessDomains.CountAsync());
    }

    // Why: a person's own notification settings are changed under a read permission, which an agent holds too. Let
    // through, it could send that person's notifications to somebody else (ADR006).
    [TestMethod]
    public async Task ACommandUnderAReadPermission_IsRefusedToAnAccountActingForThePerson()
    {
        SeedPrincipal(Permission.OrganizationNotificationsRead);
        var command = new MarkAllNotificationsReadCommand();

        await _services.SendAsync<MarkAllNotificationsReadCommand, int>(command);

        _services.Principal.ActorId = Guid.CreateVersion7();
        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => _services.SendAsync<MarkAllNotificationsReadCommand, int>(command));
    }

    // Why: a validator that is registered but never invoked is indistinguishable from one that passes. This
    // is the only test proving the 113 of them are wired to the pipeline at all.
    [TestMethod]
    public async Task AMalformedCommand_IsRejectedByItsValidator()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        var exception = await Assert.ThrowsExactlyAsync<ValidationException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(
                NewDomainCommand(ownerId, name: "Not A Valid Name")));

        Assert.IsTrue(exception.Errors.ContainsKey(nameof(CreateBusinessDomainCommand.Name)));
    }

    // Why: the pipeline order is a decision, not an accident, and this is what pins it. A request that is
    // both malformed and unauthorized must fail on validation — the cheaper check — because validation is
    // outermost. Reversing the registration order would still pass every other test in this file.
    [TestMethod]
    public async Task AMalformedAndUnauthorizedCommand_FailsValidationFirst()
    {
        var ownerId = SeedPrincipal(); // no permissions at all

        await Assert.ThrowsExactlyAsync<ValidationException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(
                NewDomainCommand(ownerId, name: "Not A Valid Name")));
    }

    // Why: the read path is a different route through the container — a read store rather than a repository,
    // and no unit of work. This proves a query resolves its store and returns a mapped read model.
    [TestMethod]
    public async Task AQueryDispatchedThroughThePipeline_ReturnsTheReadModel()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite, Permission.CatalogDomainsRead);

        var id = await _services.SendAsync<CreateBusinessDomainCommand, Guid>(NewDomainCommand(ownerId));

        var response = await _services.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
            new GetBusinessDomainByIdQuery(id));

        Assert.IsNotNull(response);
        Assert.AreEqual("payments", response.Name);
        Assert.AreEqual(BusinessDomainType.BusinessArea, response.Type);

        // Still one audit entry, from the command. Not a proof that the read skipped its commit — there was
        // nothing to commit — but it does show the read path added nothing of its own.
        Assert.AreEqual(1, await _services.Context.AuditLog.CountAsync());
    }

    // Why: reads are gated too. A query with no permission would let any authenticated caller enumerate the
    // catalog, and the permission behavior is generic over both — so this is the half of it that a
    // command-only test leaves unproven.
    [TestMethod]
    public async Task AQueryWithoutItsPermission_IsRefused()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        var id = await _services.SendAsync<CreateBusinessDomainCommand, Guid>(NewDomainCommand(ownerId));

        // The write succeeded; the read of the very same entity is refused.
        var exception = await Assert.ThrowsExactlyAsync<ForbiddenException>(() =>
            _services.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
                new GetBusinessDomainByIdQuery(id)));

        Assert.Contains("catalog:domains:read", exception.Message);
    }
}
