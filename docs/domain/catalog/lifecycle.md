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

---

← [Catalog — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Catalog — Behaviors](./behaviors.md) →
