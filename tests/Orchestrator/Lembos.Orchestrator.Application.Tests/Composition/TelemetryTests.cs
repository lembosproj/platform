using System.Diagnostics;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// The one place a refused request is recorded.
/// <para>
/// A rejected command raises no domain event and never opens a unit of work, so it reaches neither the audit
/// trail nor anything else. These tests exist because "who tried this and was refused" is a question the
/// platform has to be able to answer, and because the obvious way to answer it — logging the request — would
/// publish personal data and secrets.
/// </para>
/// </summary>
[TestClass]
public class TelemetryTests
{
    private OrchestratorServices _services = null!;
    private ActivityListener _listener = null!;
    private readonly List<Activity> _recorded = [];

    [TestInitialize]
    public void Setup()
    {
        _services = new OrchestratorServices();

        // Without a listener, StartActivity returns null and every span silently vanishes — which is exactly
        // what happens in production when nothing subscribes, and exactly why these tests subscribe.
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Lembos.Orchestrator",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _recorded.Add(activity)
        };

        ActivitySource.AddActivityListener(_listener);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _listener.Dispose();
        _services.Dispose();
    }

    private Guid SeedPrincipal(params Permission[] permissions)
    {
        var (actor, owner) = TestData.SeedPrincipals(_services.Context);
        _services.Principal.As(actor.Id).WithPermissions(permissions);
        return owner.Id;
    }

    private Activity Single() => _recorded.Single();

    private static string? Tag(Activity activity, string key) =>
        activity.Tags.FirstOrDefault(tag => tag.Key == key).Value;

    [TestMethod]
    public async Task ASuccessfulCommand_IsRecordedAsSucceeded()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        await _services.SendAsync<CreateBusinessDomainCommand, Guid>(
            new CreateBusinessDomainCommand("payments", ownerId, "BusinessArea"));

        var activity = Single();
        Assert.AreEqual("command CreateBusinessDomainCommand", activity.DisplayName);
        Assert.AreEqual("succeeded", Tag(activity, "lembos.outcome"));
        Assert.AreEqual("command", Tag(activity, "lembos.request.type"));
        Assert.AreEqual(ActivityStatusCode.Unset, activity.Status);
    }

    // Why: this is the gap the behavior exists to close. Nothing else in the platform records a refusal —
    // and repeated refusals are what probing looks like.
    [TestMethod]
    public async Task ARefusedCommand_IsRecordedAsRefused()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsRead);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(
                new CreateBusinessDomainCommand("payments", ownerId, "BusinessArea")));

        var activity = Single();
        Assert.AreEqual("refused", Tag(activity, "lembos.outcome"));
        Assert.AreEqual(nameof(ForbiddenException), Tag(activity, "lembos.error.type"));
        Assert.AreEqual(ActivityStatusCode.Error, activity.Status);
    }

    // Why: an invalid request and an unauthorized one call for different responses — one is a caller bug, the
    // other a governance signal — so they must not arrive as the same outcome.
    [TestMethod]
    public async Task AnInvalidCommand_IsRecordedDistinctlyFromARefusedOne()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);

        await Assert.ThrowsExactlyAsync<ValidationException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(
                new CreateBusinessDomainCommand("Not A Valid Name", ownerId, "BusinessArea")));

        Assert.AreEqual("invalid", Tag(Single(), "lembos.outcome"));
    }

    // Why: telemetry is outermost, so it has to record the outcomes of the layers beneath it — including the
    // one that fires before any handler runs.
    [TestMethod]
    public async Task ARequestIsRecordedEvenWhenValidationRejectsItFirst()
    {
        var ownerId = SeedPrincipal(); // no permissions: both layers would refuse

        await Assert.ThrowsExactlyAsync<ValidationException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(
                new CreateBusinessDomainCommand("Not A Valid Name", ownerId, "BusinessArea")));

        Assert.HasCount(1, _recorded);
        Assert.AreEqual("invalid", Tag(Single(), "lembos.outcome"));
    }

    [TestMethod]
    public async Task AQueryIsRecordedAsAQuery()
    {
        SeedPrincipal(Permission.CatalogDomainsRead);

        await _services.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
            new GetBusinessDomainByIdQuery(Guid.CreateVersion7()));

        var activity = Single();
        Assert.AreEqual("query", Tag(activity, "lembos.request.type"));
        Assert.AreEqual("succeeded", Tag(activity, "lembos.outcome"));
    }

    [TestMethod]
    public async Task TheActingPrincipalIsRecorded()
    {
        var (actor, owner) = TestData.SeedPrincipals(_services.Context);
        _services.Principal.As(actor.Id).WithPermissions(Permission.CatalogDomainsWrite);

        await _services.SendAsync<CreateBusinessDomainCommand, Guid>(
            new CreateBusinessDomainCommand("payments", owner.Id, "BusinessArea"));

        Assert.AreEqual(actor.Id.ToString(), Tag(Single(), "lembos.principal.id"));
    }

    // Why: this is the constraint that makes the whole behavior safe to export. A command carrying a name and
    // an email address must leave neither in the span — the obvious implementation, serialising the request,
    // would publish personal data to wherever traces go.
    [TestMethod]
    public async Task NoTagCarriesThePayload()
    {
        SeedPrincipal(Permission.OrganizationUsersInvite);

        const string Name = "Grace Hopper";
        const string Email = "grace.hopper@example.test";

        await _services.SendAsync<InviteUserCommand, Guid>(new InviteUserCommand(Name, Email));

        var activity = Single();
        var everything = string.Join(
            "|", activity.Tags.Select(tag => $"{tag.Key}={tag.Value}")) + "|" + activity.DisplayName;

        StringAssert.DoesNotMatch(everything, new System.Text.RegularExpressions.Regex(Name));
        StringAssert.DoesNotMatch(everything, new System.Text.RegularExpressions.Regex("grace"));
        StringAssert.DoesNotMatch(everything, new System.Text.RegularExpressions.Regex("example.test"));

        // The request's identity is recorded; its contents are not.
        Assert.AreEqual(nameof(InviteUserCommand), Tag(activity, "lembos.request"));
    }

    // Why: a domain rejection is neither a caller bug nor an outage — it is the model refusing something it
    // is designed to refuse, and it should read that way in a trace.
    [TestMethod]
    public async Task ADomainRejectionIsRecordedAsRejected()
    {
        var ownerId = SeedPrincipal(Permission.CatalogDomainsWrite);
        var command = new CreateBusinessDomainCommand("payments", ownerId, "BusinessArea");

        await _services.SendAsync<CreateBusinessDomainCommand, Guid>(command);
        _recorded.Clear();

        // The same qualified name twice: the handler's uniqueness check refuses it. The caller gets the
        // Application's exception, with the domain's inside it — the translation is the outermost step, so the
        // span below still saw the domain's own.
        var violation = await Assert.ThrowsExactlyAsync<RuleViolationException>(() =>
            _services.SendAsync<CreateBusinessDomainCommand, Guid>(command));
        Assert.IsInstanceOfType<Domain.Exceptions.OrchestratorDomainException>(violation.InnerException);

        Assert.AreEqual("rejected", Tag(Single(), "lembos.outcome"));
    }

    // Why: one source for the assembly, not one per closed generic. A static field on a generic type is per
    // instantiation, so declaring it on the behavior would have created 305 sources sharing a name — and a
    // host subscription might then see some requests and not others.
    [TestMethod]
    public void ThereIsExactlyOneActivitySourceAndItIsNamedForTheAssembly()
    {
        // The listener in Setup subscribes by this literal name, so every span asserted above only arrives
        // because the behavior and the subscription agree on it.
        Assert.AreEqual("Lembos.Orchestrator", OrchestratorTelemetry.Source.Name);
    }
}
