# Catalog — Lifecycle

Every Catalog type follows the same Active/Archived shape. Each declares its own status enum, so one type's values
can change without the others; all five raise the shared `CatalogEntityArchivedDomainEvent` and
`CatalogEntityRestoredDomainEvent`, which carry the entity's id and type rather than the enum value.

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Archived: Archive
    Archived --> Active: Restore
```

`Archive` throws if already archived; `Restore` throws if not archived. Strict rather than idempotent,
so a double archive surfaces as a caller error.

## Api specification versions

`Api` additionally carries the shared version machine:

```mermaid
stateDiagram-v2
    [*] --> Draft: DraftSpecVersion
    Draft --> Published: PublishVersion
    [*] --> Published: PublishSpecVersion
    Draft --> [*]: DiscardDraftSpecVersion
    Published --> Deprecated: DeprecateVersion
    Published --> Withdrawn: WithdrawVersion
    Deprecated --> Withdrawn: WithdrawVersion
    Deprecated --> Published: ReactivateVersion
    Withdrawn --> Published: ReactivateVersion
    Draft --> Withdrawn: WithdrawVersion
```

A deprecated spec version stays resolvable, so a consumer pinned to it keeps working; only Withdrawn
breaks that. `Api.CurrentSpec` returns the latest *published* version, so a deprecated one is never
handed out as the current contract.

Content is frozen at publish. An archived Api refuses new spec versions, since publishing a contract
for something no longer offered would be a promise nobody intends to keep.

## Documentation

A `Documentation` is made the first time a source is set for its entity, and keeps its row when the source is removed.
Its reads follow the ask-and-answer shape of a connection check:

```mermaid
stateDiagram-v2
    [*] --> Asked: SetSource / RequestRead
    Asked --> Reading: StartRead
    Reading --> Read: CompleteRead
    Reading --> Failed: FailRead
    Reading --> Reading: StartRead, after half an hour
    Read --> Asked: RequestRead
    Failed --> Asked: RequestRead
```

An ask made while a read runs stays open when the read ends, and the next read starts from it. `CompleteRead` takes
the snapshot and clears the failure; `FailRead` keeps the snapshot. Removing the source removes the snapshot and the
open ask.

---

← [Catalog — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Catalog — Behaviors](./behaviors.md) →
