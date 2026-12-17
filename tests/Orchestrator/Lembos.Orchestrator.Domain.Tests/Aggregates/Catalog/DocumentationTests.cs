using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// An entity's documentation is read one read at a time, asked for as a check is, and a new snapshot replaces the last
/// only when a read succeeds.
/// </summary>
[TestClass]
public class DocumentationTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly DocumentationSource Source = new("https://github.com/acme/payments", "main", "docs");

    private static readonly DocumentationFile[] Files =
    [
        new(0, "guides/run.md", "Running it", 120),
        new(1, "README.md", "Payments", 300),
        new(2, "01-design.md", "Design", 200),
        new(3, "images/flow.png", null, 5_000)
    ];

    private static Documentation WithSource()
    {
        var documentation = Documentation.Of(EntityRef.To(CatalogEntityTypes.Component, Guid.NewGuid()), Actor);
        documentation.SetSource(Source, Actor);
        documentation.ClearDomainEvents();
        return documentation;
    }

    // ── The source ──

    [TestMethod]
    public void Of_AnEntityWithoutDocumentation_IsRefused()
    {
        // Given / When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            Documentation.Of(EntityRef.To("environment", Guid.NewGuid()), Actor));
    }

    [TestMethod]
    public void SetSource_ANewSource_RecordsItAndAsksForARead()
    {
        // Given
        var documentation = Documentation.Of(EntityRef.To(CatalogEntityTypes.Api, Guid.NewGuid()), Actor);

        // When
        documentation.SetSource(Source, Actor);

        // Then
        Assert.AreEqual(Source, documentation.Source);
        Assert.IsNotNull(documentation.ReadRequestedAt);
        Assert.IsTrue(documentation.IsReading);
        Assert.IsTrue(documentation.DomainEvents!.OfType<DocumentationSourceChangedDomainEvent>().Any());
        Assert.IsTrue(documentation.DomainEvents!.OfType<DocumentationReadRequestedDomainEvent>().Any());
    }

    // Why: the same source again is no change. An audit entry and a read for nothing would follow every save of a
    // sheet whose source the person did not touch.
    [TestMethod]
    public void SetSource_TheSameSource_ChangesNothing()
    {
        // Given
        var documentation = WithSource();
        var token = documentation.ConcurrencyToken;

        // When
        documentation.SetSource(new DocumentationSource("https://github.com/acme/payments/", " main ", "/docs/"), Actor);

        // Then
        Assert.AreEqual(token, documentation.ConcurrencyToken);
        Assert.IsEmpty(documentation.DomainEvents!);
    }

    [TestMethod]
    public void SetSource_Removed_RemovesTheSnapshotAndTheAsk()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);

        // When
        documentation.SetSource(null, Actor);

        // Then
        Assert.IsNull(documentation.Source);
        Assert.IsNull(documentation.Snapshot);
        Assert.IsNull(documentation.ReadRequestedAt);
    }

    [TestMethod]
    public void RequestRead_WithNoSource_IsRefused()
    {
        // Given
        var documentation = Documentation.Of(EntityRef.To(CatalogEntityTypes.Component, Guid.NewGuid()), Actor);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => documentation.RequestRead(Actor));
    }

    [TestMethod]
    [DataRow("github.com/acme/payments")]
    [DataRow("ftp://example.com/repo")]
    [DataRow("https://github.com/acme/my repo")]
    public void Source_WithAnAddressGitDoesNotClone_IsRefused(string repository)
    {
        // Given / When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new DocumentationSource(repository, "main", null));
    }

    // Why: a folder outside the repository would read something the source does not say.
    [TestMethod]
    [DataRow("../secrets")]
    [DataRow("docs/../../etc")]
    [DataRow("docs//guides")]
    public void Source_WithAFolderOutsideTheRepository_IsRefused(string folder)
    {
        // Given / When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            new DocumentationSource("git@github.com:acme/payments.git", "main", folder));
    }

    // ── Reads ──

    [TestMethod]
    public void StartRead_WhileAnotherRuns_Waits()
    {
        // Given
        var documentation = WithSource();
        documentation.StartRead(Now);
        documentation.RequestRead(Actor);

        // When
        var second = documentation.StartRead(Now.AddMinutes(1));

        // Then
        Assert.IsNull(second);
    }

    // Why: a Worker that died mid-read records nothing. Without this, the documentation would read as being read for
    // ever, and no refresh could make another.
    [TestMethod]
    public void StartRead_AfterTheRunningReadWasLost_StartsAnother()
    {
        // Given
        var documentation = WithSource();
        var lost = documentation.StartRead(Now);
        documentation.RequestRead(Actor);

        // When
        var next = documentation.StartRead(Now + Documentation.ReadAbandonedAfter + TimeSpan.FromSeconds(1));

        // Then
        Assert.IsNotNull(next);
        Assert.AreNotEqual(lost, next);
    }

    [TestMethod]
    public void CompleteRead_TakesTheSnapshot_AndOrdersTheFirstPageFirst()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;

        // When
        var taken = documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);

        // Then
        Assert.IsTrue(taken);
        Assert.AreEqual("abc123", documentation.Snapshot!.Commit);
        CollectionAssert.AreEqual(
            new[] { "README.md", "01-design.md", "guides/run.md" },
            documentation.Snapshot.Pages.Select(page => page.Path).ToArray());
        Assert.IsNull(documentation.ReadRequestedAt);
        Assert.IsFalse(documentation.IsReading);
        Assert.IsTrue(documentation.DomainEvents!.OfType<DocumentationReadDomainEvent>().Any());
    }

    [TestMethod]
    public void CompleteRead_IndexBeforeReadme_IsTheFirstPage()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;

        // When
        documentation.CompleteRead(readId, Source, "abc123",
            [new(0, "README.md", "Readme", 1), new(1, "index.md", "Index", 1)], DocumentationLimits.Default, Now, null);

        // Then
        Assert.AreEqual("index.md", documentation.Snapshot!.FirstPage!.Path);
    }

    // Why: a folder read as a tree opens on its own page. Sorted by path alone, guides/README.md came after
    // guides/lifecycle.md, and a group's overview sat in the middle of its pages.
    [TestMethod]
    public void CompleteRead_ListsEachFoldersOwnPageFirst_ThenItsPages_ThenItsFolders()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;

        // When
        documentation.CompleteRead(readId, Source, "abc123",
        [
            new(0, "guides/lifecycle.md", "Lifecycle", 1), new(1, "guides/README.md", "Guides", 1),
            new(2, "guides/deep/a.md", "A", 1), new(3, "guides/zz.md", "Zz", 1), new(4, "README.md", "Home", 1),
            new(5, "about.md", "About", 1)
        ], DocumentationLimits.Default, Now, null);

        // Then
        CollectionAssert.AreEqual(
            new[] { "README.md", "about.md", "guides/README.md", "guides/lifecycle.md", "guides/zz.md", "guides/deep/a.md" },
            documentation.Snapshot!.Pages.Select(page => page.Path).ToArray());
    }

    // Why: a retried activity records its read twice. The second must change nothing rather than fail the retry.
    [TestMethod]
    public void CompleteRead_Again_ChangesNothing()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);
        documentation.ClearDomainEvents();
        var token = documentation.ConcurrencyToken;

        // When
        var taken = documentation.CompleteRead(readId, Source, "def456", Files, DocumentationLimits.Default, Now, null);

        // Then
        Assert.IsFalse(taken);
        Assert.AreEqual("abc123", documentation.Snapshot!.Commit);
        Assert.AreEqual(token, documentation.ConcurrencyToken);
    }

    // Why: a read of a source that was changed while it ran is documentation from somewhere the entity no longer says.
    [TestMethod]
    public void CompleteRead_OfASourceChangedMeanwhile_TakesNothing_AndReadsTheNewSource()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        documentation.SetSource(new DocumentationSource("https://github.com/acme/payments", "release", "docs"), Actor);
        documentation.ClearDomainEvents();

        // When
        var taken = documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);

        // Then
        Assert.IsFalse(taken);
        Assert.IsNull(documentation.Snapshot);
        Assert.IsNotNull(documentation.ReadRequestedAt);
        Assert.IsTrue(documentation.DomainEvents!.OfType<DocumentationReadRequestedDomainEvent>().Any());
    }

    // Why: an ask made while a read runs is about a change that read may not have seen. Closing it with that read's
    // end would leave a refresh that never happens.
    [TestMethod]
    public void CompleteRead_WithAnAskMadeWhileItRan_LeavesTheAskOpen_AndAsksForTheNextRead()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        Thread.Sleep(2);
        documentation.RequestRead(Actor);
        documentation.ClearDomainEvents();

        // When
        documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);

        // Then
        Assert.IsNotNull(documentation.ReadRequestedAt);
        Assert.IsTrue(documentation.DomainEvents!.OfType<DocumentationReadRequestedDomainEvent>().Any());
    }

    [TestMethod]
    public void CompleteRead_OverALimit_IsRefused_NamingTheLimit()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        var limits = DocumentationLimits.Default with { MaxPages = 2 };

        // When
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            documentation.CompleteRead(readId, Source, "abc123", Files, limits, Now, null));

        // Then
        StringAssert.Contains(refused.Message, "at most two are read");
    }

    [TestMethod]
    [DataRow("../outside.md")]
    [DataRow("/absolute.md")]
    [DataRow("script.js")]
    public void CompleteRead_WithAFileTheFolderCannotHold_IsRefused(string path)
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            documentation.CompleteRead(readId, Source, "abc123", [new(0, path, "x", 1)], DocumentationLimits.Default, Now, null));
    }

    [TestMethod]
    public void FailRead_KeepsTheLastSnapshot_AndSaysWhy()
    {
        // Given
        var documentation = WithSource();
        var first = documentation.StartRead(Now)!.Value;
        documentation.CompleteRead(first, Source, "abc123", Files, DocumentationLimits.Default, Now, null);
        documentation.RequestRead(Actor);
        var second = documentation.StartRead(Now.AddMinutes(1))!.Value;

        // When
        documentation.FailRead(second, Source, "The branch main was not found.", Now.AddMinutes(2), null);

        // Then
        Assert.AreEqual("abc123", documentation.Snapshot!.Commit);
        Assert.AreEqual("The branch main was not found.", documentation.LastFailure!.Message);
        Assert.IsFalse(documentation.IsReading);
    }

    [TestMethod]
    public void CompleteRead_AfterAFailure_ClearsIt()
    {
        // Given
        var documentation = WithSource();
        documentation.FailRead(documentation.StartRead(Now)!.Value, Source, "Refused.", Now, null);
        documentation.RequestRead(Actor);
        var readId = documentation.StartRead(Now)!.Value;

        // When
        documentation.CompleteRead(readId, Source, "abc123", Files, DocumentationLimits.Default, Now, null);

        // Then
        Assert.IsNull(documentation.LastFailure);
    }

    // Why: a read of the source before a change failing says nothing about the source set now, and shown as its
    // failure it would send the reader looking for a fault that is not there.
    [TestMethod]
    public void FailRead_OfASourceChangedMeanwhile_RecordsNothing_AndReadsTheNewSource()
    {
        // Given
        var documentation = WithSource();
        var readId = documentation.StartRead(Now)!.Value;
        documentation.SetSource(new DocumentationSource("https://github.com/acme/payments", "release", "docs"), Actor);

        // When
        var recorded = documentation.FailRead(readId, Source, "'docs' is not a folder in the repository.", Now, null);

        // Then
        Assert.IsFalse(recorded);
        Assert.IsNull(documentation.LastFailure);
        Assert.IsNotNull(documentation.ReadRequestedAt);
    }

    // Why: a read taken for lost may still be recorded before its replacement's start is saved. Removing its files then
    // would leave the snapshot just taken pointing at nothing.
    [TestMethod]
    public void StartRead_ReplacingALostRead_KeepsItsFiles()
    {
        // Given
        var documentation = WithSource();
        var first = documentation.StartRead(Now)!.Value;
        documentation.CompleteRead(first, Source, "abc", Files, DocumentationLimits.Default, Now, null);
        documentation.RequestRead(Actor);
        var lost = documentation.StartRead(Now)!.Value;
        documentation.RequestRead(Actor);

        // When
        var next = documentation.StartRead(Now + Documentation.ReadAbandonedAfter + TimeSpan.FromSeconds(1))!.Value;

        // Then
        CollectionAssert.AreEquivalent(new[] { first, lost, next }, documentation.KeptReads.ToArray());
    }

    // ── Limits ──

    [TestMethod]
    public void Limits_AnImageOverItsLimit_AreExceeded_NamingTheImage()
    {
        // Given
        var limits = DocumentationLimits.Default;

        // When
        var exceeded = limits.Exceeded([new DocumentationFile(0, "big.png", null, limits.MaxImageBytes + 1)]);

        // Then
        StringAssert.Contains(exceeded, "big.png");
    }

    [TestMethod]
    public void Limits_AFolderOverTheTotal_AreExceeded()
    {
        // Given
        var limits = DocumentationLimits.Default with { MaxSnapshotBytes = 100 };

        // When
        var exceeded = limits.Exceeded([new DocumentationFile(0, "a.md", "A", 60), new DocumentationFile(1, "b.md", "B", 60)]);

        // Then
        StringAssert.Contains(exceeded, "a folder is read up to");
    }
}
