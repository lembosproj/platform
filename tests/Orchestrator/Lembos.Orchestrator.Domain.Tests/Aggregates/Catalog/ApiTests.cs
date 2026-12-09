using Lembos.Core.Catalog;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// Api is the only Catalog type with versioned content, so it is the only one built on
/// VersionedCatalogEntity. A specification is a contract, and "what did this contract look
/// like when that integration was written" is a question consumers ask — so most of what is
/// covered here is that each published version stays readable and immutable.
/// </summary>
[TestClass]
public class ApiTests
{
    private static QualifiedName Name(string name = "checkout-api") =>
        QualifiedName.In("payments", name);

    private static Api CreateApi(
        Guid? ownerId = null,
        ApiType type = ApiType.OpenApi,
        LifecycleStage? lifecycle = null,
        Guid? softwareSystemId = null,
        CatalogMetadata? metadata = null) =>
        new(
            name: Name(),
            ownerId: ownerId ?? Guid.CreateVersion7(),
            type: type,
            lifecycle: lifecycle ?? LifecycleStage.Production,
            softwareSystemId: softwareSystemId,
            metadata: metadata,
            createdById: null);

    // ── Construction ──

    [TestMethod]
    public void Constructor_WithValidArguments_SetsDefaultsAndRaisesCreatedEventWithPayload()
    {
        // Given
        var ownerId = Guid.CreateVersion7();
        var softwareSystemId = Guid.CreateVersion7();

        // When
        var api = CreateApi(ownerId, softwareSystemId: softwareSystemId);

        // Then
        Assert.AreEqual("payments/checkout-api", api.Name.ToString());
        Assert.AreEqual(ownerId, api.OwnerId);
        Assert.AreEqual(ApiType.OpenApi, api.Type);
        Assert.AreEqual(LifecycleStage.Production, api.Lifecycle);
        Assert.AreEqual(softwareSystemId, api.SoftwareSystemId);
        Assert.AreEqual(ApiStatus.Active, api.Status);
        Assert.AreEqual(1, api.ConcurrencyToken);

        var raised = api.DomainEvents!.OfType<ApiCreatedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout-api", raised.Name);
        Assert.AreEqual("OpenApi", raised.Type);
        Assert.AreEqual("production", raised.Lifecycle);
        Assert.AreEqual(softwareSystemId, raised.SoftwareSystemId);
    }

    [TestMethod]
    public void ToRef_ProducesApiTypeReference()
    {
        // Given
        var api = CreateApi();

        // When / Then
        Assert.AreEqual("api", api.ToRef().Type);
        Assert.AreEqual(api.Id, api.ToRef().Id);
    }

    // Why: an Api may exist without a System — it can be a shared contract that no
    // single system owns. This is the one Catalog type where that is true.
    [TestMethod]
    public void Constructor_WithoutSystem_IsAccepted()
    {
        // Given / When
        var api = CreateApi(softwareSystemId: null);

        // Then
        Assert.IsNull(api.SoftwareSystemId);
    }

    // Why: an undefined enum value would reach the store and later fail to render or
    // match, so the cast-from-int path is rejected at construction.
    [TestMethod]
    public void Constructor_WithUndefinedApiType_Throws()
    {
        // Given / When
        var construct = () => CreateApi(type: (ApiType)999);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Note: constructed directly rather than through CreateApi, whose
    // `lifecycle ?? Production` default would substitute a valid stage before the
    // constructor ever saw the null.
    [TestMethod]
    public void Constructor_WithNullLifecycle_Throws()
    {
        // Given / When
        var construct = () => new Api(
            name: Name(), ownerId: Guid.CreateVersion7(), type: ApiType.OpenApi,
            lifecycle: null!, softwareSystemId: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithEmptyOwner_Throws()
    {
        // Given / When
        var construct = () => CreateApi(ownerId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: an Api can be declared before its contract is written, so it starts with
    // no current spec rather than an empty one.
    [TestMethod]
    public void Constructor_LeavesCurrentSpecNull()
    {
        // Given / When
        var api = CreateApi();

        // Then
        Assert.IsNull(api.CurrentSpec);
        Assert.IsEmpty(api.Versions);
    }

    // ── Specification versions ──

    [TestMethod]
    public void PublishSpecVersion_PublishesImmediatelyAndBecomesCurrent()
    {
        // Given
        var api = CreateApi();
        api.ClearDomainEvents();

        // When
        var version = api.PublishSpecVersion(
            versionTag: "1.0.0", content: "openapi: 3.0.0", contentType: "application/yaml",
            url: null, description: "first cut", publishedByUserId: Guid.CreateVersion7());

        // Then
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.AreEqual(version, api.CurrentSpec);
        var raised = api.DomainEvents!.OfType<ApiSpecVersionPublishedDomainEvent>().Single();
        Assert.AreEqual("1.0.0", raised.VersionTag);
        Assert.AreEqual(version.Id, raised.SpecVersionId);
    }

    // Why: publishing 2.0.0 must leave 1.0.0 readable. A consumer written against the
    // older contract needs to see what it agreed to, which is the whole reason a spec
    // accumulates versions rather than being overwritten.
    [TestMethod]
    public void PublishSpecVersion_Twice_KeepsBothAndPrefersTheNewer()
    {
        // Given
        var api = CreateApi();
        var first = api.PublishSpecVersion("1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        var second = api.PublishSpecVersion("2.0.0", "v2", "application/yaml", null, null, Guid.CreateVersion7());

        // Then
        Assert.HasCount(2, api.Versions);
        Assert.AreEqual(second, api.CurrentSpec);
        Assert.AreEqual("v1", api.FindVersion("1.0.0")!.Content);
        Assert.AreEqual(VersionStatus.Published, first.Status);
    }

    // Why: the core immutability guarantee, at the level that matters for a contract —
    // a published spec cannot be rewritten under the consumers who already read it.
    [TestMethod]
    public void UpdateContent_OnPublishedSpecVersion_Throws()
    {
        // Given
        var api = CreateApi();
        var version = api.PublishSpecVersion("1.0.0", "original", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        var rewrite = () => version.UpdateContent("rewritten", "application/yaml", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(rewrite);
        Assert.AreEqual("original", version.Content);
    }

    // Why: a contract still being designed should be editable, which is what the draft
    // state is for. It must not be visible as the current spec while it is a draft.
    [TestMethod]
    public void DraftSpecVersion_IsEditableAndNotCurrent()
    {
        // Given
        var api = CreateApi();

        // When
        var draft = api.DraftSpecVersion("2.0.0-rc1", "draft body", "application/yaml", null, null, Guid.CreateVersion7());
        draft.UpdateContent("revised draft", "application/yaml", null);

        // Then
        Assert.AreEqual(VersionStatus.Draft, draft.Status);
        Assert.AreEqual("revised draft", draft.Content);
        Assert.IsNull(api.CurrentSpec);
    }

    [TestMethod]
    public void PublishVersion_OnADraft_MakesItCurrent()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("1.0.0", "body", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        api.PublishVersion(draft.Id, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(draft, api.CurrentSpec);
        Assert.IsNotEmpty(api.DomainEvents!.OfType<ApiSpecVersionPublishedDomainEvent>());
    }

    // Why: a spec must carry either inline content or a URL. Neither would make the
    // version an announcement of a contract nobody can read.
    [TestMethod]
    public void PublishSpecVersion_WithNeitherContentNorUrl_Throws()
    {
        // Given
        var api = CreateApi();

        // When
        var publish = () => api.PublishSpecVersion("1.0.0", null, null, null, null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    [TestMethod]
    public void PublishSpecVersion_WithUrlOnly_IsAccepted()
    {
        // Given
        var api = CreateApi();

        // When
        var version = api.PublishSpecVersion(
            "1.0.0", null, null, "https://specs.example/checkout.yaml", null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual("https://specs.example/checkout.yaml", version.Url);
    }

    // Why: a version tag is how a consumer cites the contract it was built against.
    // Two versions sharing a tag would make that citation ambiguous.
    [TestMethod]
    public void PublishSpecVersion_WithDuplicateVersionTag_Throws()
    {
        // Given
        var api = CreateApi();
        api.PublishSpecVersion("1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        var publishAgain = () => api.PublishSpecVersion(
            "1.0.0", "different", "application/yaml", null, null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publishAgain);
    }

    // Why: content changes must change the hash, so "did the contract actually move"
    // is answerable without diffing the bodies.
    [TestMethod]
    public void PublishSpecVersion_WithDifferentContent_ProducesDifferentContentHash()
    {
        // Given
        var api = CreateApi();

        // When
        var first = api.PublishSpecVersion("1.0.0", "body-one", "application/yaml", null, null, Guid.CreateVersion7());
        var second = api.PublishSpecVersion("2.0.0", "body-two", "application/yaml", null, null, Guid.CreateVersion7());

        // Then
        Assert.AreNotEqual(first.ContentHash, second.ContentHash);
        Assert.StartsWith("sha256:", first.ContentHash!);
    }

    // Why: deprecating a spec version must not break consumers already pinned to it —
    // it stays resolvable but stops being the version handed out as current.
    [TestMethod]
    public void DeprecateVersion_LeavesSpecResolvableButNoLongerCurrent()
    {
        // Given
        var api = CreateApi();
        var version = api.PublishSpecVersion("1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());
        api.ClearDomainEvents();

        // When
        api.DeprecateVersion(version.Id, "superseded by 2.0.0", Guid.CreateVersion7());

        // Then
        Assert.IsTrue(version.IsResolvable);
        Assert.IsNull(api.CurrentSpec);
        var raised = api.DomainEvents!.OfType<ApiSpecVersionStatusChangedDomainEvent>().Single();
        Assert.AreEqual("Published", raised.OldStatus);
        Assert.AreEqual("Deprecated", raised.NewStatus);
    }

    // ── A draft, section by section ──

    // Why: a draft exists from its first sheet (ADR017), before anyone has a document to give it — refusing an empty
    // one made "New version" a form that had to be finished in one sitting.
    [TestMethod]
    public void DraftSpecVersion_StartsEmpty_AndIsRefusedPublishingUntilItHasADocument()
    {
        // Given
        var api = CreateApi();

        // When
        var draft = api.DraftSpecVersion("2.0.0", copyFromVersionId: null, "wip", Guid.CreateVersion7());

        // Then
        Assert.IsFalse(draft.HasDocument);
        Assert.AreEqual(ReadinessStatus.Blocked, api.ReadinessOf(draft).Sections.Single().Status);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => api.PublishVersion(draft.Id, Guid.CreateVersion7()));
    }

    // Why: reshaping the contract in force is what authoring a version usually is; starting it empty would ask the
    // author to paste the whole document again to change one operation.
    [TestMethod]
    public void DraftSpecVersion_FromAnother_CarriesItsDocument_NotItsNotes()
    {
        // Given
        var api = CreateApi();
        var published = api.PublishSpecVersion("1.0.0", "v1 body", "application/yaml", null, "first", Guid.CreateVersion7());

        // When
        var draft = api.DraftSpecVersion("2.0.0", published.Id, null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual("v1 body", draft.Content);
        Assert.AreEqual("application/yaml", draft.ContentType);
        Assert.IsNull(draft.Description);
        Assert.AreEqual(published.ContentHash, draft.ContentHash);
    }

    // Why: the point of staging a draft. A contract being designed is revised several times before it is offered,
    // and each version keeps the tag it was drafted under.
    [TestMethod]
    public void SetDraftDocument_ReplacesTheDocument_AndRaisesAnAmendment()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", "first pass", "application/yaml", null, "wip", Guid.CreateVersion7());
        api.ClearDomainEvents();

        // When
        api.SetDraftDocument(draft.Id, "second pass", "application/json", null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual("second pass", draft.Content);
        Assert.AreEqual("application/json", draft.ContentType);
        Assert.AreEqual("wip", draft.Description);

        var raised = api.DomainEvents!.OfType<ApiSpecVersionAmendedDomainEvent>().Single();
        Assert.AreEqual(draft.Id, raised.SpecVersionId);
        Assert.AreEqual(draft.ContentHash, raised.ContentHash);
    }

    // Why: content and URL are two carriers of one thing. A draft left holding both would make "where is the
    // contract" ambiguous for everything downstream that reads one of the two.
    [TestMethod]
    public void SetDraftDocument_SwitchingToAUrl_ClearsTheInlineBody()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", "inline body", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        api.SetDraftDocument(draft.Id, null, "application/yaml", "https://specs.example.com/checkout.yaml", Guid.CreateVersion7());

        // Then
        Assert.IsNull(draft.Content);
        Assert.IsNull(draft.ContentType);
        Assert.AreEqual("https://specs.example.com/checkout.yaml", draft.Url);
    }

    // Why: notes are their own section — saving them must never touch the document a reviewer is reading.
    [TestMethod]
    public void SetDraftNotes_ChangesOnlyTheNotes()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", "body", "application/yaml", null, null, Guid.CreateVersion7());
        var hash = draft.ContentHash;

        // When
        api.SetDraftNotes(draft.Id, "  ready for review  ", Guid.CreateVersion7());

        // Then
        Assert.AreEqual("ready for review", draft.Description);
        Assert.AreEqual(hash, draft.ContentHash);
        Assert.AreEqual("body", draft.Content);
    }

    // Why: the immutability guarantee, reached through the aggregate rather than the version. A published version
    // is what consumers wrote code against, so the only correction is a new version.
    [TestMethod]
    public void SetDraftDocument_OnAPublishedVersion_Throws()
    {
        // Given
        var api = CreateApi();
        var version = api.PublishSpecVersion("1.0.0", "original", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        var set = () => api.SetDraftDocument(version.Id, "rewritten", "application/yaml", null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
        Assert.AreEqual("original", version.Content);
    }

    // Why: emptying both carriers would leave a tag pointing at nothing a consumer could read; a section is never
    // left emptier than a draft starts.
    [TestMethod]
    public void SetDraftDocument_WithNeitherContentNorUrl_ThrowsAndLeavesTheDraftAlone()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", "body", "application/yaml", null, null, Guid.CreateVersion7());

        // When
        var set = () => api.SetDraftDocument(draft.Id, null, null, null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
        Assert.AreEqual("body", draft.Content);
    }

    // Why: an archived Api is not on offer, so revising a contract for it is work on a promise nobody intends to keep.
    [TestMethod]
    public void SetDraftDocument_WhenApiArchived_Throws()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", "body", "application/yaml", null, null, Guid.CreateVersion7());
        api.Archive(Guid.CreateVersion7());

        // When
        var set = () => api.SetDraftDocument(draft.Id, "revised", "application/yaml", null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
        Assert.AreEqual("body", draft.Content);
    }

    // Why: the draft exists from its first sheet, so a mistyped tag must not mean discarding it — but a published tag
    // is what a consumer pins to.
    [TestMethod]
    public void RenameDraftSpecVersion_RenamesADraft_AndNeverAPublishedVersion()
    {
        // Given
        var api = CreateApi();
        var published = api.PublishSpecVersion("1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());
        var draft = api.DraftSpecVersion("2.0.O", copyFromVersionId: null, null, Guid.CreateVersion7());

        // When
        api.RenameDraftSpecVersion(draft.Id, "2.0.0", Guid.CreateVersion7());

        // Then
        Assert.AreEqual("2.0.0", draft.VersionTag);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => api.RenameDraftSpecVersion(published.Id, "1.0.1", Guid.CreateVersion7()));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => api.RenameDraftSpecVersion(draft.Id, "1.0.0", Guid.CreateVersion7()));
    }

    // Why: an abandoned design frees its tag, and the trail still says it existed — the row itself is gone.
    [TestMethod]
    public void DiscardDraftSpecVersion_RemovesIt_AndRecordsWhichTagItHeld()
    {
        // Given
        var api = CreateApi();
        var draft = api.DraftSpecVersion("2.0.0", copyFromVersionId: null, null, Guid.CreateVersion7());
        api.ClearDomainEvents();

        // When
        api.DiscardDraftSpecVersion(draft.Id, Guid.CreateVersion7());

        // Then
        Assert.IsNull(api.FindVersion(draft.Id));
        Assert.AreEqual("2.0.0", api.DomainEvents!.OfType<ApiSpecVersionDiscardedDomainEvent>().Single().VersionTag);
    }

    // Why: an archived Api is not on offer, so accepting a new contract version for it
    // would be publishing a promise nobody intends to keep.
    [TestMethod]
    public void PublishSpecVersion_WhenApiArchived_Throws()
    {
        // Given
        var api = CreateApi();
        api.Archive(Guid.CreateVersion7());

        // When
        var publish = () => api.PublishSpecVersion(
            "1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // ── ChangeType / ChangeLifecycle / ChangeSoftwareSystem ──

    [TestMethod]
    public void ChangeType_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var api = CreateApi(type: ApiType.OpenApi);
        api.ClearDomainEvents();

        // When
        api.ChangeType(ApiType.GraphQL, Guid.CreateVersion7());

        // Then
        var raised = api.DomainEvents!.OfType<ApiTypeChangedDomainEvent>().Single();
        Assert.AreEqual("OpenApi", raised.OldType);
        Assert.AreEqual("GraphQL", raised.NewType);
    }

    [TestMethod]
    public void ChangeType_ToUndefinedValue_Throws()
    {
        // Given
        var api = CreateApi();

        // When
        var change = () => api.ChangeType((ApiType)999, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void ChangeLifecycle_ToDifferentStage_RaisesEventWithStageValues()
    {
        // Given
        var api = CreateApi(lifecycle: LifecycleStage.Beta);
        api.ClearDomainEvents();

        // When
        api.ChangeLifecycle(LifecycleStage.Deprecated, Guid.CreateVersion7());

        // Then
        var raised = api.DomainEvents!.OfType<ApiLifecycleChangedDomainEvent>().Single();
        Assert.AreEqual("beta", raised.OldLifecycle);
        Assert.AreEqual("deprecated", raised.NewLifecycle);
    }

    [TestMethod]
    public void ChangeLifecycle_ToSameStage_IsNoOp()
    {
        // Given
        var api = CreateApi(lifecycle: LifecycleStage.Production);
        api.ClearDomainEvents();

        // When
        api.ChangeLifecycle(LifecycleStage.Production, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(api.DomainEvents ?? []);
    }

    // Why: an Api's System is optional, so both attaching and detaching are legal and
    // both need recording.
    [TestMethod]
    public void ChangeSystem_ToNull_Detaches()
    {
        // Given
        var softwareSystemId = Guid.CreateVersion7();
        var api = CreateApi(softwareSystemId: softwareSystemId);
        api.ClearDomainEvents();

        // When
        api.ChangeSoftwareSystem(null, Guid.CreateVersion7());

        // Then
        Assert.IsNull(api.SoftwareSystemId);
        var raised = api.DomainEvents!.OfType<ApiSoftwareSystemChangedDomainEvent>().Single();
        Assert.AreEqual(softwareSystemId, raised.OldSoftwareSystemId);
        Assert.IsNull(raised.NewSoftwareSystemId);
    }

    // ── Rename / metadata ──

    [TestMethod]
    public void Rename_ToDifferentName_RaisesRenamedEvent()
    {
        // Given
        var api = CreateApi();
        api.ClearDomainEvents();

        // When
        api.Rename(QualifiedName.In("payments", "checkout-api-v2"), Guid.CreateVersion7());

        // Then
        var raised = api.DomainEvents!.OfType<CatalogEntityRenamedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout-api", raised.OldName);
        Assert.AreEqual("payments/checkout-api-v2", raised.NewName);
        Assert.AreEqual("api", raised.EntityType);
    }

    // Why: VersionedCatalogEntity duplicates the thin metadata delegation that
    // CatalogEntity has, so it has to be proven to behave identically — otherwise Api
    // would silently be the one type whose metadata edits go unaudited.
    [TestMethod]
    public void UpdateDescription_RaisesDescriptionChangedEvent_SameAsNonVersionedTypes()
    {
        // Given
        var api = CreateApi(metadata: new CatalogMetadata("old", null, null));
        api.ClearDomainEvents();

        // When
        api.UpdateDescription("new", Guid.CreateVersion7());

        // Then
        var raised = api.DomainEvents!.OfType<CatalogEntityDescriptionChangedDomainEvent>().Single();
        Assert.AreEqual("old", raised.OldDescription);
        Assert.AreEqual("new", raised.NewDescription);
        Assert.AreEqual("api", raised.EntityType);
    }

    // ── Archive / Restore / ChangeOwner ──

    [TestMethod]
    public void Archive_RaisesCatalogEntityArchivedDomainEvent_WithApiEntityType()
    {
        // Given
        var api = CreateApi();
        api.ClearDomainEvents();

        // When
        api.Archive(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ApiStatus.Archived, api.Status);
        var raised = api.DomainEvents!.OfType<CatalogEntityArchivedDomainEvent>().Single();
        Assert.AreEqual("api", raised.EntityType);
    }

    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var api = CreateApi();
        api.Archive(Guid.CreateVersion7());

        // When
        var archiveAgain = () => api.Archive(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    [TestMethod]
    public void Restore_RaisesCatalogEntityRestoredDomainEvent_WithApiEntityType()
    {
        // Given
        var api = CreateApi();
        api.Archive(Guid.CreateVersion7());
        api.ClearDomainEvents();

        // When
        api.Restore(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ApiStatus.Active, api.Status);
        var raised = api.DomainEvents!.OfType<CatalogEntityRestoredDomainEvent>().Single();
        Assert.AreEqual("api", raised.EntityType);
    }

    // Why: restoring must reopen the door that EnsureAcceptingNewVersions closed, or
    // an un-archived Api would stay permanently unable to publish a contract.
    [TestMethod]
    public void PublishSpecVersion_AfterRestore_IsAcceptedAgain()
    {
        // Given
        var api = CreateApi();
        api.Archive(Guid.CreateVersion7());
        api.Restore(Guid.CreateVersion7());

        // When
        var version = api.PublishSpecVersion(
            "1.0.0", "v1", "application/yaml", null, null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(version, api.CurrentSpec);
    }

    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var api = CreateApi();

        // When
        var restore = () => api.Restore(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    [TestMethod]
    public void ChangeOwner_RaisesCatalogEntityOwnerChangedDomainEvent_WithOldAndNewOwnerIds()
    {
        // Given
        var oldOwnerId = Guid.CreateVersion7();
        var newOwnerId = Guid.CreateVersion7();
        var api = CreateApi(ownerId: oldOwnerId);
        api.ClearDomainEvents();

        // When
        api.ChangeOwner(newOwnerId, Guid.CreateVersion7());

        // Then
        var raised = api.DomainEvents!.OfType<CatalogEntityOwnerChangedDomainEvent>().Single();
        Assert.AreEqual(oldOwnerId, raised.OldOwnerId);
        Assert.AreEqual(newOwnerId, raised.NewOwnerId);
        Assert.AreEqual("api", raised.EntityType);
    }

    [TestMethod]
    public void ChangeOwner_WithEmptyOwnerId_Throws()
    {
        // Given
        var api = CreateApi();

        // When
        var changeOwner = () => api.ChangeOwner(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }
}
