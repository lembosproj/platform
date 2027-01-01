using System.Text;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>
/// A component's documentation source set, a read started as the trigger starts it, its files staged and the read
/// recorded by the Worker, and a page rendered from the store, through the handlers and the database.
/// </summary>
[TestClass]
public class DocumentationHandlerTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _folder = null!;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _folder = new TranscriptFolder();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    private DocumentationStore Store() => new(new FileTranscriptObjects(_folder.Root), _folder.Protector);

    private DocumentationIndex Index(OrchestratorDbContext context) =>
        new(context, Store(), DocumentationSearchLanguage.Default, NullLogger<DocumentationIndex>.Instance);

    private Task<Page<DocumentationMatchModel>> SearchAsync(string text, params Permission[] holds) =>
        SearchAsync(text, null, holds);

    private async Task<Page<DocumentationMatchModel>> SearchAsync(string text, Guid? subjectId, params Permission[] holds)
    {
        await using var reading = _database.NewContext();
        return await new SearchDocumentationQueryHandler(
                new DocumentationSearch(reading, DocumentationSearchLanguage.Default, Store(),
                    NullLogger<DocumentationSearch>.Instance), new TestPrincipal(Guid.NewGuid()) { Permissions = holds })
            .Handle(new SearchDocumentationQuery(text, subjectId, new PagingArguments(10)), CancellationToken.None);
    }

    /// <summary>
    /// A component's documentation, read with two pages, as the Worker records it: from the repository's <c>docs</c>
    /// folder, or from its root, where the same pages are under <c>docs/</c>.
    /// </summary>
    private async Task<Guid> ReadDocumentationAsync(Guid actorId, Guid componentId, bool fromTheRoot = false)
    {
        var folder = fromTheRoot ? "" : "docs";
        var under = fromTheRoot ? "docs/" : "";

        await SetSourceAsync(actorId, new(componentId, ReadFrom.Repository, ReadFrom.Ref, folder));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        var readId = (await StartAsync(documentationId))!.Value;

        await StageAsync(documentationId, readId,
            (0, "# Checkout\n\nTakes payments.\n\n## Rotate the key\n\nRun `rotate-key` before the release.\n"),
            (1, "# Running it\n\n```mermaid\nflowchart LR\n  rotate --> key\n```\n\nScale the pods.\n"));

        await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, readId, ReadFrom with { Folder = folder }, "abc",
            [new(0, $"{under}README.md", "Checkout", 80), new(1, $"{under}run.md", "Running it", 60)]));

        return documentationId;
    }

    /// <summary>A second component, in the first one's system.</summary>
    private async Task<Guid> AnotherComponentAsync(Guid actorId)
    {
        var context = _database.Context;
        var first = await context.Components.AsNoTracking().FirstAsync();
        var other = TestData.Component(first.OwnerId, actorId, first.SoftwareSystemId, "payments-api");
        context.Components.Add(other);
        await context.SaveChangesAsync();
        return other.Id;
    }

    private async Task<(Guid ActorId, Guid ComponentId)> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        context.SoftwareSystems.Add(system);
        context.Components.Add(component);
        await context.SaveChangesAsync();
        return (actor.Id, component.Id);
    }

    private DocumentationSubjects Subjects(OrchestratorDbContext context, Guid actorId, bool reaches = true) => new(
        new DocumentationRepository(context),
        new BusinessDomainRepository(context),
        new SoftwareSystemRepository(context),
        new ComponentRepository(context),
        new ApiRepository(context),
        new ResourceRepository(context),
        new BlueprintRepository(context),
        Store(),
        Index(context),
        new TestOwnershipGuard(reaches),
        new TestPrincipal(actorId));

    private async Task SetSourceAsync(Guid actorId, SetComponentDocumentationSourceCommand command, bool reaches = true)
    {
        await using var writing = _database.NewContext();
        await new SetComponentDocumentationSourceCommandHandler(Subjects(writing, actorId, reaches))
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<Guid?> StartAsync(Guid documentationId)
    {
        await using var writing = _database.NewContext();
        var started = await new StartDocumentationReadCommandHandler(new DocumentationRepository(writing), Store(), TimeProvider.System)
            .Handle(new StartDocumentationReadCommand(documentationId), CancellationToken.None);
        await writing.SaveChangesAsync();
        return started;
    }

    private async Task StageAsync(Guid documentationId, Guid readId, params (int Index, string Content)[] files)
    {
        await using var writing = _database.NewContext();
        await new StageDocumentationFilesCommandHandler(new DocumentationRepository(writing), Store())
            .Handle(new StageDocumentationFilesCommand(
                documentationId, readId,
                [.. files.Select(file => new DocumentationFileContentInput(
                    file.Index, Convert.ToBase64String(Encoding.UTF8.GetBytes(file.Content))))]),
                CancellationToken.None);
    }

    private async Task<bool> RecordAsync(RecordDocumentationReadCommand command)
    {
        await using var writing = _database.NewContext();
        var recorded = await new RecordDocumentationReadCommandHandler(
                new DocumentationRepository(writing), Index(writing), DocumentationLimits.Default, TimeProvider.System,
                new TestPrincipal(null))
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
        return recorded;
    }

    private async Task<Documentation> DocumentationOfAsync(Guid componentId)
    {
        await using var reading = _database.NewContext();
        return (await new DocumentationRepository(reading)
            .GetBySubjectAsync(EntityRef.To(CatalogEntityTypes.Component, componentId)))!;
    }

    private static readonly DocumentationSourceInput ReadFrom = new("https://github.com/acme/checkout.git", "main", "docs");

    private static SetComponentDocumentationSourceCommand SetSource(Guid componentId) =>
        new(componentId, "https://github.com/acme/checkout.git", "main", "docs");

    [TestMethod]
    public async Task SetSource_KeepsTheSource_AndAsksForARead()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();

        // When
        await SetSourceAsync(actorId, SetSource(componentId));

        // Then
        var documentation = await DocumentationOfAsync(componentId);
        Assert.AreEqual("https://github.com/acme/checkout.git", documentation.Source!.Repository);
        Assert.AreEqual("docs", documentation.Source.Folder);
        Assert.IsNotNull(documentation.ReadRequestedAt);
    }

    [TestMethod]
    public async Task SetSource_OnAComponentNotReached_IsRefused_AndKeepsNothing()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();

        // When
        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => SetSourceAsync(actorId, SetSource(componentId), reaches: false));

        // Then
        await using var reading = _database.NewContext();
        Assert.AreEqual(0, await reading.Documentation.CountAsync());
    }

    [TestMethod]
    public async Task SetSource_OfAComponentThatDoesNotExist_IsNotFound()
    {
        // Given
        var (actorId, _) = await SeedAsync();

        // When / Then
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => SetSourceAsync(actorId, SetSource(Guid.NewGuid())));
    }

    [TestMethod]
    public async Task Refresh_WithNoSource_IsRefused()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await using var writing = _database.NewContext();

        // When / Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await new RefreshComponentDocumentationCommandHandler(Subjects(writing, actorId))
                .Handle(new RefreshComponentDocumentationCommand(componentId), CancellationToken.None));
    }

    [TestMethod]
    public async Task ARead_StagedAndRecorded_IsTheDocumentationShown_AndItsPagesRender()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await SetSourceAsync(actorId, SetSource(componentId));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        var readId = (await StartAsync(documentationId))!.Value;

        // When
        await StageAsync(documentationId, readId,
            (0, "# Checkout\n\nSee [running it](guides/run.md#start) and ![the flow](images/flow.png)."),
            (1, "# Running it\n\n## Start\n"),
            (2, "png bytes"));

        var recorded = await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, readId, ReadFrom, "abc123",
            [new(0, "README.md", "Checkout", 80), new(1, "guides/run.md", "Running it", 20), new(2, "images/flow.png", null, 9)]));

        // Then
        Assert.IsTrue(recorded);

        await using var reading = _database.NewContext();
        var model = (await new DocumentationReadStore(reading).GetBySubjectIdsAsync([componentId]))[componentId];
        Assert.AreEqual("abc123", model.Snapshot!.Commit);
        Assert.IsFalse(model.Reading);
        CollectionAssert.AreEqual(new[] { "README.md", "guides/run.md" }, model.Snapshot.Pages.Select(page => page.Path).ToArray());
        Assert.AreEqual("https://github.com/acme/checkout/tree/main/docs", model.Source!.FolderUrl);

        var page = await new DocumentationPages(new DocumentationRepository(reading), Store())
            .ReadPageAsync(documentationId, null, "?tab=docs&page={path}");

        Assert.AreEqual("README.md", page!.Path);
        StringAssert.Contains(page.Html, "href=\"?tab=docs&amp;page=guides%2Frun.md#doc-start\"");
        StringAssert.Contains(page.Html, "src=\"data:image/png;base64,");
    }

    // Why: a read replaced since — its source changed, or it was taken for lost — must not overwrite the one running,
    // and a retried activity's record must not fail.
    [TestMethod]
    public async Task Record_OfAReadNotRunning_RecordsNothing()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await SetSourceAsync(actorId, SetSource(componentId));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        await StartAsync(documentationId);

        // When
        var recorded = await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, Guid.NewGuid(), ReadFrom, Failure: "The branch is gone."));

        // Then
        Assert.IsFalse(recorded);
        Assert.IsNull((await DocumentationOfAsync(componentId)).LastFailure);
    }

    [TestMethod]
    public async Task Record_AFailure_KeepsWhy()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await SetSourceAsync(actorId, SetSource(componentId));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        var readId = (await StartAsync(documentationId))!.Value;

        // When
        await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, readId, ReadFrom, Failure: "'main' is not a tag, branch or commit."));

        // Then
        var documentation = await DocumentationOfAsync(componentId);
        Assert.AreEqual("'main' is not a tag, branch or commit.", documentation.LastFailure!.Message);
        Assert.IsFalse(documentation.IsReading);
    }

    // Why: a removed source's files are a private repository's, copied; no read comes afterwards to remove them.
    [TestMethod]
    public async Task RemovingTheSource_RemovesItsFiles()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await SetSourceAsync(actorId, SetSource(componentId));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        var readId = (await StartAsync(documentationId))!.Value;
        await StageAsync(documentationId, readId, (0, "# Shown"));
        await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, readId, ReadFrom, "abc", [new(0, "README.md", "Shown", 7)]));

        // When
        await SetSourceAsync(actorId, new SetComponentDocumentationSourceCommand(componentId, null, null, null));

        // Then
        Assert.IsNull(await Store().ReadAsync(documentationId, readId, 0));
        Assert.IsNull((await DocumentationOfAsync(componentId)).Snapshot);
    }

    // Why: the files of a snapshot replaced, and of a read that never finished, would stay in the bucket for ever.
    [TestMethod]
    public async Task StartingARead_RemovesWhatEarlierReadsLeft_ButNotTheSnapshotShown()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await SetSourceAsync(actorId, SetSource(componentId));
        var documentationId = (await DocumentationOfAsync(componentId)).Id;
        var shown = (await StartAsync(documentationId))!.Value;
        await StageAsync(documentationId, shown, (0, "# Shown"));
        await RecordAsync(new RecordDocumentationReadCommand(
            documentationId, shown, ReadFrom, "abc", [new(0, "README.md", "Shown", 7)]));
        var abandoned = Guid.NewGuid();
        await Store().WriteAsync(documentationId, abandoned, 0, [1, 2, 3]);

        await using (var writing = _database.NewContext())
        {
            var documentation = await new DocumentationRepository(writing).GetByIdAsync(documentationId);
            documentation!.RequestRead(actorId);
            await writing.SaveChangesAsync();
        }

        // When
        await StartAsync(documentationId);

        // Then
        Assert.IsNull(await Store().ReadAsync(documentationId, abandoned, 0));
        Assert.IsNotNull(await Store().ReadAsync(documentationId, shown, 0));
    }

    // ── Search ──

    // Why: a match that opened a page at its top would leave the reader to find the line again; one under the wrong
    // heading would open them somewhere else.
    [TestMethod]
    public async Task Search_FindsTheSection_ItsHeading_AndTheLine_WithTheWordsMarked()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        var found = await SearchAsync("rotate key", Permission.CatalogComponentsRead);

        // Then
        var match = found.Items.Single();
        Assert.AreEqual("checkout-api", match.Subjects[0].Name.Split('/')[^1]);
        Assert.AreEqual("README.md", match.Path);
        Assert.AreEqual("Rotate the key", match.Heading);
        Assert.AreEqual("doc-rotate-the-key", match.Anchor);
        Assert.IsNotNull(match.Excerpt);
        StringAssert.Contains(match.Excerpt, "rotate-key");
        Assert.IsNotEmpty(match.Marks);
        Assert.AreEqual("rotate", match.Excerpt.Substring(match.Marks[0].Start, match.Marks[0].Length));
    }

    // Why: a diagram's source is not prose; matching it would send a reader to a picture of the word.
    [TestMethod]
    public async Task Search_DoesNotMatchADiagramsSource()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        var found = await SearchAsync("flowchart", Permission.CatalogComponentsRead);

        // Then
        Assert.IsEmpty(found.Items);
    }

    // Why: documentation is read under its entity's read permission, and search must not be a way around it.
    [TestMethod]
    public async Task Search_LeavesOutWhatTheReaderMayNotRead()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        var found = await SearchAsync("payments", Permission.InfrastructureBlueprintsRead);

        // Then
        Assert.IsEmpty(found.Items);
    }

    // Why: a removed source's pages are not the entity's any more; finding them would open a tab that shows nothing.
    [TestMethod]
    public async Task RemovingTheSource_RemovesItFromSearch()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        await SetSourceAsync(actorId, new SetComponentDocumentationSourceCommand(componentId, null, null, null));

        // Then
        Assert.IsEmpty((await SearchAsync("payments", Permission.CatalogComponentsRead)).Items);
    }

    // Why: documentation read before search was built would never be found, though its pages are in the store.
    [TestMethod]
    public async Task IndexMissing_IndexesASnapshotReadBeforeSearch_FromTheStore()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        var documentationId = await ReadDocumentationAsync(actorId, componentId);

        await using (var forgetting = _database.NewContext())
        {
            forgetting.Set<DocumentationSection>().RemoveRange(forgetting.Set<DocumentationSection>());
            await forgetting.SaveChangesAsync();
        }

        // When
        await using (var writing = _database.NewContext())
        {
            Assert.AreEqual(1, await Index(writing).IndexMissingAsync());
            await writing.SaveChangesAsync();
        }

        // Then
        Assert.HasCount(1, (await SearchAsync("payments", Permission.CatalogComponentsRead)).Items);
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.Set<DocumentationSection>().AllAsync(section => section.DocumentationId == documentationId));
    }

    // Why: two entities that read one folder of one repository show the same page; listed once per entity, a search
    // repeats every page, and each entity's link must open the page by the path it has in that entity's folder.
    [TestMethod]
    public async Task APageTwoEntitiesShow_IsFoundOnce_NamingEach_ByItsOwnPath()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        var otherId = await AnotherComponentAsync(actorId);
        await ReadDocumentationAsync(actorId, componentId);
        await ReadDocumentationAsync(actorId, otherId, fromTheRoot: true);

        // When
        var found = await SearchAsync("rotate", Permission.CatalogComponentsRead);

        // Then
        var match = found.Items.Single();
        Assert.HasCount(2, match.Subjects);
        Assert.AreEqual("README.md", match.Subjects.Single(subject => subject.Id == componentId).Path);
        Assert.AreEqual("docs/README.md", match.Subjects.Single(subject => subject.Id == otherId).Path);
    }

    // Why: a Docs tab's search is of that entity's documentation alone; another entity's pages there would open in a
    // tab that does not have them.
    [TestMethod]
    public async Task ASearchOfOneEntity_FindsOnlyItsPages()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        var otherId = await AnotherComponentAsync(actorId);
        await ReadDocumentationAsync(actorId, componentId);
        await ReadDocumentationAsync(actorId, otherId, fromTheRoot: true);

        // When
        var found = await SearchAsync("rotate", otherId, Permission.CatalogComponentsRead);

        // Then
        var match = found.Items.Single();
        Assert.AreEqual(otherId, match.Subjects.Single().Id);
        Assert.AreEqual("docs/README.md", match.Path);
    }

    // Why: rows indexed in the language set before keep its stems. Left there, a search in the new language would miss
    // them, or match them by words they were not indexed with.
    [TestMethod]
    public async Task ChangingTheLanguage_IndexesEveryPageAgainInIt_FromTheStore()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        int removed;
        await using (var writing = _database.NewContext())
        {
            var german = new DocumentationIndex(writing, Store(), new DocumentationSearchLanguage("German"),
                NullLogger<DocumentationIndex>.Instance);

            removed = await german.UseLanguageAsync();
            await german.IndexMissingAsync();
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var sections = await reading.Set<DocumentationSection>().ToListAsync();
        Assert.IsGreaterThan(0, removed);
        Assert.HasCount(removed, sections);
        Assert.IsTrue(sections.All(section => section.Language == "german"));
    }

    // Why: the database keeps no page text, so the line comes from the store. A page the store lost must cost the
    // match its line, not fail every search that finds it.
    [TestMethod]
    public async Task APageTheStoreNoLongerHas_IsFoundWithoutALine()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);
        Directory.Delete(_folder.Root, recursive: true);

        // When
        var found = await SearchAsync("rotate", Permission.CatalogComponentsRead);

        // Then
        var match = found.Items.Single();
        Assert.IsNull(match.Excerpt);
        Assert.IsEmpty(match.Marks);
        Assert.AreEqual("doc-rotate-the-key", match.Anchor);
    }

    [TestMethod]
    public void ALanguagePostgresHasNoConfigurationFor_IsRefused() =>
        Assert.ThrowsExactly<ArgumentException>(() => new DocumentationSearchLanguage("klingon"));

    [TestMethod]
    [DataRow("https://github.com/acme/checkout.git", "main", "docs", "https://github.com/acme/checkout/tree/main/docs")]
    [DataRow("git@gitlab.com:acme/checkout.git", "release/1", "", "https://gitlab.com/acme/checkout/-/tree/release/1")]
    [DataRow("https://git.example.com/acme/checkout", "main", "docs", null)]
    public void FolderUrl_IsKnownOnlyForGitHubAndGitLab(string repository, string reference, string folder, string? expected)
    {
        // Given
        var source = new DocumentationSource(repository, reference, folder);

        // When / Then
        Assert.AreEqual(expected, RepositoryLinks.FolderUrl(source));
    }

    // ── A page's text ──

    private async Task<DocumentationPageTextModel?> TextAsync(Guid subjectId, string? path, params Permission[] holds)
    {
        await using var reading = _database.NewContext();
        return await new GetDocumentationPageTextQueryHandler(
                new DocumentationPageReader(reading, Store()), new TestPrincipal(Guid.NewGuid()) { Permissions = holds })
            .Handle(new GetDocumentationPageTextQuery(subjectId, path), CancellationToken.None);
    }

    // Why: an answer that quotes a page has to say whose page it is and at which commit, or nobody can check it.
    [TestMethod]
    public async Task APagesText_IsItsMarkdown_WithItsEntityAndCommit()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When
        var match = (await SearchAsync("scale", Permission.CatalogComponentsRead)).Items.Single();
        var page = await TextAsync(match.Subjects[0].Id, match.Subjects[0].Path, Permission.CatalogComponentsRead);

        // Then
        Assert.IsNotNull(page);
        StringAssert.StartsWith(page.Markdown, "# Running it\n\n```mermaid");
        Assert.AreEqual("Running it", page.Title);
        Assert.AreEqual(CatalogEntityTypes.Component, page.SubjectType);
        Assert.AreEqual("default/checkout-api", page.SubjectName);
        Assert.AreEqual("abc", page.Commit);
        Assert.AreEqual("abc", match.Commit);
    }

    [TestMethod]
    public async Task APagesText_WithNoPath_IsTheFirstPage()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When / Then
        Assert.AreEqual("README.md", (await TextAsync(componentId, null, Permission.CatalogComponentsRead))?.Path);
        Assert.IsNull(await TextAsync(componentId, "missing.md", Permission.CatalogComponentsRead));
    }

    // Why: documentation is read under its entity's read permission, and this must not be a way around it.
    [TestMethod]
    public async Task APagesText_IsNotForAReaderWhoMayNotReadItsEntity()
    {
        // Given
        var (actorId, componentId) = await SeedAsync();
        await ReadDocumentationAsync(actorId, componentId);

        // When / Then
        Assert.IsNull(await TextAsync(componentId, null, Permission.InfrastructureBlueprintsRead));
    }
}
