using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// An edit sent with the version its caller read: refused when somebody else's change came first, accepted when
/// it did not, and held to nothing when no version is sent (ADR008).
/// </summary>
/// <remarks>
/// Mostly through the pipeline, because the check is the behavior and the context together. The two handler-level
/// tests pin where the comparison is made — at the load — which the pipeline alone cannot tell apart from a check
/// made after the handler.
/// </remarks>
[TestClass]
public class ExpectedConcurrencyTokenTests
{
    private OrchestratorServices _services = null!;
    private Guid _apiId;

    [TestInitialize]
    public void Setup()
    {
        _services = new OrchestratorServices();

        var (actor, owner) = TestData.SeedPrincipals(_services.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        _services.Context.Apis.Add(api);
        _services.Context.SaveChanges();

        _apiId = api.Id;
        _services.Principal.As(actor.Id).WithPermissions(Permission.CatalogApisWrite);
    }

    [TestCleanup]
    public void Cleanup() => _services.Dispose();

    private Task RenameAsync(string name, long? expectedConcurrencyToken = null) =>
        _services.SendAsync<RenameApiCommand, Guid>(new RenameApiCommand(_apiId, name, expectedConcurrencyToken));

    private async Task<(string Name, long Version)> StoredAsync()
    {
        await using var reading = _services.Database.NewContext();
        var api = await reading.Apis.SingleAsync(candidate => candidate.Id == _apiId);
        return (api.Name.Name, api.ConcurrencyToken);
    }

    // Why: the reason the argument exists. A sheet opened before a colleague's save used to send its values
    // straight over that save, because nothing told the server which version they were chosen against.
    [TestMethod]
    public async Task AnEditAgainstAnOlderVersion_IsRefused_AndCommitsNothing()
    {
        // Given — read at 1, then somebody else's rename moves it to 2.
        await RenameAsync("checkout-v2");

        // When
        var refused = await Assert.ThrowsExactlyAsync<StaleConcurrencyTokenException>(() =>
            RenameAsync("checkout-v3", expectedConcurrencyToken: 1));

        // Then
        Assert.AreEqual("Changed since you read it; re-read and try again.", refused.Message);
        Assert.AreEqual((1L, 2L), (refused.Expected, refused.Current));
        Assert.AreEqual(("checkout-v2", 2L), await StoredAsync());
    }

    [TestMethod]
    public async Task AnEditAgainstTheCurrentVersion_SavesAsBefore()
    {
        await RenameAsync("checkout-v2", expectedConcurrencyToken: 1);

        Assert.AreEqual(("checkout-v2", 2L), await StoredAsync());
    }

    // Why: the argument is optional so that every existing caller — activities, the Worker, older clients —
    // keeps working. Held to a version it never sent, each of them would start failing.
    [TestMethod]
    public async Task AnEditThatExpectsNothing_IsHeldToNothing()
    {
        await RenameAsync("checkout-v2");
        await RenameAsync("checkout-v3");

        Assert.AreEqual(("checkout-v3", 3L), await StoredAsync());
    }

    // Why: a draft is inside its root, so the version a caller read is the root's. A draft edit that compared
    // the draft's own row would never see a rename, an owner change or another draft's edit.
    [TestMethod]
    public async Task ADraftEdit_ExpectsTheRootsVersion()
    {
        // Given — a draft at version 2, then somebody else's notes move the root to 3.
        var draftId = await _services.SendAsync<DraftApiSpecVersionCommand, Guid>(
            new DraftApiSpecVersionCommand(_apiId, "2.0.0"));
        await _services.SendAsync<SetApiSpecDraftNotesCommand, Guid>(
            new SetApiSpecDraftNotesCommand(_apiId, draftId, "theirs"));

        // When / Then
        await Assert.ThrowsExactlyAsync<StaleConcurrencyTokenException>(() =>
            _services.SendAsync<SetApiSpecDraftNotesCommand, Guid>(
                new SetApiSpecDraftNotesCommand(_apiId, draftId, "mine", ExpectedConcurrencyToken: 2)));

        await _services.SendAsync<SetApiSpecDraftNotesCommand, Guid>(
            new SetApiSpecDraftNotesCommand(_apiId, draftId, "mine", ExpectedConcurrencyToken: 3));
        Assert.AreEqual(4L, (await StoredAsync()).Version);
    }

    // Why: compared at the load, a stale edit is told it is stale before the domain judges it. Compared after
    // the handler, a stale rename onto a name the newer version freed up — or took — would be answered with
    // that rule instead, and the caller would fix the wrong thing.
    [TestMethod]
    public async Task TheComparison_IsMadeWhereTheAggregateIsLoaded()
    {
        // Given
        await RenameAsync("checkout-v2");
        await using var writing = _services.Database.NewContext();
        using var holding = ((IExpectedConcurrencyToken)writing).Expect(_apiId, 1);

        // When — the repository's own load, before the handler reaches the domain.
        await Assert.ThrowsExactlyAsync<StaleConcurrencyTokenException>(() =>
            new ApiRepository(writing).GetAsync(_apiId));
    }

    // Why: a policy facts resolver loads the aggregate before the handler does, and the tracker reports a load once.
    // An expectation that only listened for loads would compare nothing for every governed command.
    [TestMethod]
    public async Task AnAggregateAlreadyLoaded_IsComparedWhenTheExpectationIsHeld()
    {
        await RenameAsync("checkout-v2");
        await using var writing = _services.Database.NewContext();
        _ = await new ApiRepository(writing).GetAsync(_apiId);

        Assert.ThrowsExactly<StaleConcurrencyTokenException>(() => ((IExpectedConcurrencyToken)writing).Expect(_apiId, 1));

        using var current = ((IExpectedConcurrencyToken)writing).Expect(_apiId, 2);
        Assert.IsTrue(((IExpectedConcurrencyToken)writing).Compared);
    }
}
