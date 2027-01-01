using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>
/// An API specification version drafted a section at a time, read for readiness by the server, and published only
/// when that reading withholds nothing — through the handlers and the database (ADR017).
/// </summary>
[TestClass]
public class ApiSpecDraftTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid ActorId, Api Api)> SeedAsync()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();
        return (actor.Id, api);
    }

    private async Task<Guid> StartDraftAsync(Guid actorId, Guid apiId)
    {
        await using var writing = _database.NewContext();
        var id = await new StartApiSpecDraftCommandHandler(new ApiRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())
            .Handle(new StartApiSpecDraftCommand(apiId, "2.0.0"), CancellationToken.None);
        await writing.SaveChangesAsync();
        return id;
    }

    private async Task SetDocumentAsync(Guid actorId, Guid apiId, Guid versionId, string content, string contentType)
    {
        await using var writing = _database.NewContext();
        await new SetApiSpecDraftDocumentCommandHandler(new ApiRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())
            .Handle(new SetApiSpecDraftDocumentCommand(apiId, versionId, content, contentType), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<ReadinessSectionDto>?> ReadinessAsync(Guid versionId)
    {
        await using var reading = _database.NewContext();
        return await new GetApiSpecVersionReadinessQueryHandler(new ApiRepository(reading))
            .Handle(new GetApiSpecVersionReadinessQuery(versionId), CancellationToken.None);
    }

    private async Task<bool> PublishRefusedAsync(Guid actorId, Guid apiId)
    {
        await using var writing = _database.NewContext();

        try
        {
            await new PublishApiSpecDraftCommandHandler(new ApiRepository(writing), new TestPrincipal(actorId), new TestOwnershipGuard())
                .Handle(new PublishApiSpecDraftCommand(apiId, "2.0.0"), CancellationToken.None);
            return false;
        }
        catch (OrchestratorDomainException)
        {
            return true;
        }
    }

    // Why: a draft is stored from its first sheet, and its document is a section saved on its own — a mapping or copy
    // mistake in either hides from domain tests.
    [TestMethod]
    public async Task ADraftStartedEmpty_KeepsTheDocumentSavedLater()
    {
        // Given
        var (actorId, api) = await SeedAsync();
        var draftId = await StartDraftAsync(actorId, api.Id);

        // When
        await SetDocumentAsync(actorId, api.Id, draftId, "openapi: 3.1.0", "application/yaml");

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new ApiRepository(reading).GetSpecVersionByIdAsync(draftId))!;
        Assert.AreEqual("openapi: 3.1.0", draft.Content);
        Assert.AreEqual("application/yaml", draft.ContentType);
    }

    // Why: the document's own validation. A contract that does not parse as the format it names is one no consumer
    // can read, and the band must say so before Publish is pressed — under the section it is about.
    [TestMethod]
    public async Task ADocumentThatDoesNotParseAsItsFormat_IsBlocked()
    {
        // Given
        var (actorId, api) = await SeedAsync();
        var draftId = await StartDraftAsync(actorId, api.Id);
        await SetDocumentAsync(actorId, api.Id, draftId, "{ \"openapi\": ", "application/json");

        // When
        var document = (await ReadinessAsync(draftId))!.Single(section => section.Section == ApiSections.Document);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, document.Status);
        Assert.Contains("does not parse as JSON", document.Note);
    }

    // Why: a protobuf file or a GraphQL schema is not JSON or YAML; parsing it as one would refuse every contract
    // of those kinds.
    [TestMethod]
    public async Task ADocumentNamingNoParsedFormat_IsNotParsed()
    {
        // Given
        var (actorId, api) = await SeedAsync();
        var draftId = await StartDraftAsync(actorId, api.Id);
        await SetDocumentAsync(actorId, api.Id, draftId, "syntax = \"proto3\"; service Checkout {}", "text/x-protobuf");

        // When
        var readiness = await ReadinessAsync(draftId);

        // Then
        Assert.AreEqual(ReadinessStatus.Ready, readiness!.Single(section => section.Section == ApiSections.Document).Status);
    }

    // Why: YamlDotNet before 18.1.2 overflowed the stack on a key that contains itself, which no handler can catch, so one
    // pasted document stopped the Orchestrator (GHSA-r5w3-c3gf-w53h).
    [TestMethod]
    public async Task Readiness_OfADocumentWhoseKeyContainsItself_Answers()
    {
        // Given
        var (actorId, api) = await SeedAsync();
        var draftId = await StartDraftAsync(actorId, api.Id);
        await SetDocumentAsync(actorId, api.Id, draftId, "? &a [*a]\n: 1\n", "application/yaml");

        // When
        var readiness = await ReadinessAsync(draftId);

        // Then
        Assert.IsNotNull(readiness);
    }

    // Why: the property this reading exists for — the band and publish give one answer, for each rule.
    [TestMethod]
    public async Task PublishRefusesExactlyWhenReadinessWithholds()
    {
        var cases = new (string Name, string? Content, string? ContentType)[]
        {
            ("no document", null, null),
            ("unparseable", "a: [b", "application/yaml"),
            ("parses", "openapi: 3.1.0", "application/yaml")
        };

        foreach (var (name, content, contentType) in cases)
        {
            // Given
            _database.Dispose();
            _database = new OrchestratorDatabase();
            var (actorId, api) = await SeedAsync();
            var draftId = await StartDraftAsync(actorId, api.Id);

            if (content is not null)
                await SetDocumentAsync(actorId, api.Id, draftId, content, contentType!);

            // When
            var withholds = (await ReadinessAsync(draftId))!
                .Any(section => section.Status is ReadinessStatus.Blocked or ReadinessStatus.Pending);
            var refused = await PublishRefusedAsync(actorId, api.Id);

            // Then
            Assert.AreEqual(withholds, refused, $"'{name}': readiness and publish disagree.");
        }
    }
}
