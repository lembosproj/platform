# Catalog — Behaviors

## Publish an Api specification

```mermaid
sequenceDiagram
    actor CI
    participant Api
    participant SpecVersion as ApiSpecVersion

    CI->>Api: PublishSpecVersion("2.0.0", content, contentType, url, description, publishedBy)
    Api->>SpecVersion: new ApiSpecVersion(...) — content hash computed
    Api->>SpecVersion: Publish() — content now immutable
    Api-->>Api: raise ApiSpecVersionPublishedDomainEvent(specVersionId, versionTag)
    Note over Api: CurrentSpec is now 2.0.0 (1.0.0 stays readable)
```

## Draft an Api specification, section by section

```mermaid
sequenceDiagram
    actor Author
    participant Api
    participant SpecVersion as ApiSpecVersion

    Author->>Api: DraftSpecVersion("2.0.0", copyFromVersionId?, description, createdBy)
    Api->>SpecVersion: empty, or another version's document — staged, not published
    Note over Api: a contract being designed, not yet offered to consumers

    loop while still a draft
        Author->>Api: SetDraftDocument / SetDraftNotes / RenameDraftSpecVersion
        Api-->>Api: raise ApiSpecVersionAmendedDomainEvent(specVersionId, versionTag, contentHash)
    end

    Author->>Api: PublishVersion(specVersionId) — refused while ReadinessOf(version) withholds anything
    Api-->>Api: raise ApiSpecVersionPublishedDomainEvent(specVersionId, versionTag)
```

A draft exists from its first sheet, before anyone has a document to give it (ADR017). Its document — inline, or
where it lives — is one section, set whole because the two are carriers of one thing; it is refused empty, so a
section is never left emptier than a draft starts. Its notes are another. A draft's tag can be renamed, and a draft
discarded (`DiscardDraftSpecVersion`, raising `ApiSpecVersionDiscardedDomainEvent`); every section refuses anything
but a draft, and an archived Api: a published contract is what consumers wrote code against, so correcting one means
publishing another version.

`ReadinessOf(version)` is what publishing refuses from and what the version's `readiness` field shows: the document
section is blocked until there is one. The application adds the document's own validation under the same section —
an inline document whose content type names JSON or YAML must parse as it; any other format is held as written.
`PublishSpecVersion`, which adds and publishes at once for a document CI generates, is held to the same reading.

## Reparent a BusinessDomain or Component

Both take the intended parent's full ancestor chain, because one instance cannot see the rest of the
hierarchy. One containment check catches direct self-parenting and deeper cycles alike. A cyclic tree
is not a validation nicety: any traversal of it would fail to terminate.

BusinessDomain also takes the intended parent's **type**, because the ladder rule compares the two and
the aggregate cannot read the parent. A parent id supplied without a type is rejected rather than
accepted unchecked, so the rule cannot be bypassed by omitting an argument.

```mermaid
sequenceDiagram
    actor Caller
    participant App as Application layer
    participant Entity as BusinessDomain / Component

    App->>App: walk ancestor chain of the intended parent
    App->>Entity: ChangeParent(parentId, ancestorIds, modifiedBy)
    Note over App,Entity: BusinessDomain also receives the parent's BusinessDomainType
    alt this entity's own Id is in ancestorIds
        Entity-->>App: throw (would create a cycle)
    else parent is not strictly broader (BusinessDomain only)
        Entity-->>App: throw (invalid nesting)
    else
        Entity-->>Entity: raise BusinessDomainParentChangedDomainEvent(old, new)
    end
```

`IBusinessDomainRepository.GetAncestorIdsAsync` and `IComponentRepository.GetAncestorIdsAsync` supply
the chain. `Group.ChangeParent` in [Organization](../organization/README.md) uses the identical shape.

## Retype a BusinessDomain

`ChangeType` needs two facts the aggregate cannot see: its parent's type, and whether it has children.
The second is what stops a populated `BusinessArea` being demoted to a `Capability`, which would break
the invariant at the children rather than at the domain being edited.

```mermaid
sequenceDiagram
    actor Caller
    participant App as Application layer
    participant Domain as BusinessDomain

    App->>App: resolve parent's type, count child domains
    App->>Domain: ChangeType(newType, parentType, hasChildDomains, modifiedBy)
    alt parent is not strictly broader than newType
        Domain-->>App: throw (invalid nesting)
    else hasChildDomains and newType cannot parent
        Domain-->>App: throw (would orphan the children)
    else
        Domain-->>Domain: raise BusinessDomainTypeChangedDomainEvent(old, new)
    end
```

## Change dependencies

```mermaid
sequenceDiagram
    actor Caller
    participant Component

    Caller->>Component: ReplaceDependencies([Provides(apiId), Consumes(otherApiId), OnResource(dbId)], modifiedBy)
    Component-->>Component: validate type/target pairs, reject self-dependency, dedupe
    alt set unchanged
        Component-->>Caller: no event, no change
    else
        Component-->>Component: raise ComponentDependenciesChangedDomainEvent(old, new)
    end
```

Before the set is replaced, the handler refuses to remove a `DependsOn` edge that one of the entry's spec versions
in service (published or deprecated) reads an output from. A spec reads only the entries its subject declares a
dependency on, so removing one would leave that version reading nothing at its next placement. The refusal names
the versions and the outputs (`CatalogDependencyGuard`). A resource's `ReplaceDependencies` is guarded the same way.
A component's and a resource's `dependencyReads` field lists those reads, so a caller offers a remove only on the
others.

## Rename, change metadata, change ownership

The namespace is part of the name, so moving an entity between namespaces is a `Rename`. That is how a
component transfers between teams.

Metadata mutators (`UpdateDescription`, `ReplaceTags`, `ReplaceLinks`) diff before raising, so a no-op edit — what an
idempotent `PUT` sends — leaves no audit entry for a change that never happened. Tags compare as a set, since the same
tags in a different order describe the same entity; links compare as a sequence, since a catalog page renders them in
order.

`ChangeOwner` comes from `OwnedEntity`. Ownership decides whether a principal reaches this entity at
all ([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)), so changing it changes
who may act on the entity rather than being a metadata edit.

## Archiving while still depended on

Archiving a Component or a Resource is refused while a spec version still in service reads from it: the `Archive`
command handler asks first (`CatalogArchiveGuard`) and names those versions. Nothing refuses archiving a
SoftwareSystem that still has active Components, an Api that Components provide or consume, or an entity that other
catalog entries depend on.

Both checks are queries across aggregates, so they live in the Application layer. A domain method cannot make them
without depending on a repository.

## Set, read and show documentation

`Documentation.SetSource(source, actor)` records where an entity's documentation is, and asks for a read. The same
source again changes nothing; `null` removes the source and the snapshot. `RequestRead` asks again, and is refused when
no source is set. Both are under the entity's write permission and reach, one command per type of entity
(`SetComponentDocumentationSourceCommand`, `RefreshComponentDocumentationCommand`, …).

A pipeline asks for every source a push touched at once, with `RefreshDocumentationOnPushCommand`. A
`DocumentationPush` is the repository, the ref and the files the push changed, and `Touches(source)` says whether the
source reads that repository at that ref from a folder that holds one of the files; with no files, every folder does.
`GitRepositoryName` is what makes two addresses one repository. The command returns how many reads it asked for, zero
when nothing was touched, and is under `catalog:documentation:refresh`, without reach
([ADR021](../../architecture-decisions/adr021-documentation-from-team-repositories.md)).

`GetDocumentationPageTextQuery` reads one page as Markdown, with its entity and the commit, for a reader that is not a
browser.

`DocumentationSource` refuses a repository Git does not clone (`https://`, `ssh://` or `git@host:path`), an empty ref,
and a folder outside the repository (`..`, `.` or an empty segment). It trims a trailing slash from the repository and
the slashes around the folder, so one place is written one way.

`StartRead(now)` starts the read an open ask waits for and returns its id, or nothing while another read runs; one
running half an hour is taken for lost. `CompleteRead(readId, readFrom, commit, files, limits, …)` takes a snapshot
only for the read running and only of the source set now: a read of a changed source ends with nothing taken and the
next read asked for, and `FailRead` of such a read records no failure either. `CompleteRead` refuses files the folder
could not hold — a path outside it, a file neither a page nor an
image, two files at one path or one place — and files over a limit, naming the limit. `FailRead` records why, and keeps
the snapshot. `KeptReads` names the reads whose files the store keeps: the snapshot's, the read running, and one a
`StartRead` just replaced, which may still be recorded. Each returns false, changing nothing, for a read that is not the one running, so a retried activity is
safe.

The snapshot lists the folder's `index.md`, or else its `README.md`, first, then the other pages by path, then the
images.

## Domain event catalog

Every event name is kebab-case (`component-lifecycle-changed`), so it can be searched for in logs or
an audit store.

The entities' events are audit-only. A catalog edit is a declaration, and nothing in the platform reacts
to a declaration with a side effect. The reactions belong to Delivery, where intent becomes work.
`WorkflowTriggerMap.For` decides which events start work (see ADR007), and it maps none of these.

Documentation is the exception: `DocumentationReadRequestedDomainEvent` starts a read in the Orchestrator, and
`DocumentationReadStartedDomainEvent` runs it on the Worker. Both are progress, with no audit entry: the change or the
person that asked is already recorded.

| Event                                            | Raised by      | Trigger                                                         |
|--------------------------------------------------|----------------|-----------------------------------------------------------------|
| `CatalogEntityOwnerChangedDomainEvent`           | any type       | `ChangeOwner`                                                   |
| `CatalogEntityRenamedDomainEvent`                | any type       | `Rename`                                                        |
| `CatalogEntityDescriptionChangedDomainEvent`     | any type       | `UpdateDescription`                                             |
| `CatalogEntityTagsChangedDomainEvent`            | any type       | `ReplaceTags`                                                   |
| `CatalogEntityLinksChangedDomainEvent`           | any type       | `ReplaceLinks`                                                  |
| `CatalogEntityArchivedDomainEvent`               | any type       | `Archive`                                                       |
| `CatalogEntityRestoredDomainEvent`               | any type       | `Restore`                                                       |
| `BusinessDomainCreatedDomainEvent`               | BusinessDomain | constructor                                                     |
| `BusinessDomainTypeChangedDomainEvent`           | BusinessDomain | `ChangeType`                                                    |
| `BusinessDomainParentChangedDomainEvent`         | BusinessDomain | `ChangeParent`                                                  |
| `SoftwareSystemCreatedDomainEvent`               | SoftwareSystem | constructor                                                     |
| `SoftwareSystemBusinessDomainChangedDomainEvent` | SoftwareSystem | `ChangeBusinessDomain`                                          |
| `ComponentCreatedDomainEvent`                    | Component      | constructor                                                     |
| `ComponentBlueprintChangedDomainEvent`           | Component      | `ChangeBlueprint`                                               |
| `ComponentLifecycleChangedDomainEvent`           | Component      | `ChangeLifecycle`                                               |
| `ComponentSoftwareSystemChangedDomainEvent`      | Component      | `ChangeSoftwareSystem`                                          |
| `ComponentParentChangedDomainEvent`              | Component      | `ChangeParent`                                                  |
| `ComponentDependenciesChangedDomainEvent`        | Component      | `ReplaceDependencies`                                           |
| `ResourceCreatedDomainEvent`                     | Resource       | constructor                                                     |
| `ResourceBlueprintChangedDomainEvent`            | Resource       | `ChangeBlueprint`                                               |
| `ResourceSoftwareSystemChangedDomainEvent`       | Resource       | `ChangeSoftwareSystem`                                          |
| `ResourceDependenciesChangedDomainEvent`         | Resource       | `ReplaceDependencies`                                           |
| `ApiCreatedDomainEvent`                          | Api            | constructor                                                     |
| `ApiTypeChangedDomainEvent`                      | Api            | `ChangeType`                                                    |
| `ApiLifecycleChangedDomainEvent`                 | Api            | `ChangeLifecycle`                                               |
| `ApiSoftwareSystemChangedDomainEvent`            | Api            | `ChangeSoftwareSystem`                                          |
| `ApiSpecVersionPublishedDomainEvent`             | Api            | `PublishSpecVersion` / `PublishVersion`                         |
| `ApiSpecVersionAmendedDomainEvent`               | Api            | `SetDraftDocument` / `SetDraftNotes` / `RenameDraftSpecVersion` |
| `ApiSpecVersionDiscardedDomainEvent`             | Api            | `DiscardDraftSpecVersion`                                       |
| `ApiSpecVersionStatusChangedDomainEvent`         | Api            | `DeprecateVersion` / `WithdrawVersion` / `ReactivateVersion`    |
| `DocumentationSourceChangedDomainEvent`          | Documentation  | `SetSource`                                                     |
| `DocumentationReadDomainEvent`                   | Documentation  | `CompleteRead`                                                  |
| `DocumentationReadFailedDomainEvent`             | Documentation  | `FailRead`                                                      |
| `DocumentationReadRequestedDomainEvent`          | Documentation  | `SetSource` / `RequestRead` / a read ending with an ask open    |
| `DocumentationReadStartedDomainEvent`            | Documentation  | `StartRead`                                                     |

Every event carries the values it records rather than only an id, because the audit log is built from
these payloads. An event reporting only that something changed cannot answer what it changed to.

---

← [Catalog — Lifecycle](./lifecycle.md) · [Domain index](../README.md) · [Infrastructure — Domain Model](../infrastructure/README.md) →
