# Catalog — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md), and
versioning, `EntityRef`, and `QualifiedName` in
[ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Catalog answers *what software exists and how is it related*. It is **purely definitional**: it
records declarations, never runtime facts.

That boundary is the module's defining property. A Component says what a deployable unit of software
is and what it needs. It says nothing about where it runs, at what version, or whether it is healthy.
Those answers differ per environment and per slot, so they live on Delivery's `WorkloadInstance`, and
the environment-agnostic declaration behind them on Delivery's `InstanceSpec` — for a `Resource` as
much as for a `Component`. Keeping them out of here is what lets one component run different versions
in different places.

---

## Ubiquitous language

| Term                      | Meaning                                                                                                                                                                               |
|---------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **BusinessDomain**        | A grouping of software systems representing an area of the business. Can nest under a broader business domain.                                                                        |
| **BusinessDomainType**    | Where a domain sits in the ladder. A closed set: `BusinessArea`, then `Capability`. Lower is broader, and nesting is validated against it.                                            |
| **SoftwareSystem**        | A group of Components, Apis, and Resources forming a capability. Optionally belongs to a BusinessDomain. Carries no type of its own.                                                  |
| **Component**             | A deployable unit of software. Always belongs to a SoftwareSystem, and always declares the Blueprint that defines what it is.                                                         |
| **Api**                   | An interface provided or required by Components. May exist without a SoftwareSystem.                                                                                                  |
| **ApiSpecVersion**        | One published version of an Api's specification, inline or by URL. Immutable once published.                                                                                          |
| **Resource**              | An external dependency — database, cache, queue — that is provisioned rather than deployed. Always belongs to a SoftwareSystem, and always declares the Blueprint that provisions it. |
| **CatalogDependency**     | One edge in the catalog graph: what an entity provides, consumes, or depends on, held as an `EntityRef`.                                                                              |
| **CatalogMetadata**       | The descriptive payload every type carries: description, tags, links.                                                                                                                 |
| **Documentation**         | An entity's documentation: its source and the last snapshot read from it. One per business domain, software system, component, API, resource or blueprint that has a source.          |
| **DocumentationSource**   | Where documentation is read from: a Git repository, a branch or tag, and a folder of Markdown in it.                                                                                  |
| **DocumentationSnapshot** | What one successful read found, pinned to the commit it read: the pages and images, listed in the database and kept in the transcript store.                                          |
| **DocumentationPush**     | A push to a repository as a pipeline tells it: the repository, the ref and the files it changed. It says which sources it touched.                                                    |
| **GitRepositoryName**     | Which repository an address names, however it is written: its host and path, compared without case.                                                                                   |
| **LifecycleStage**        | How production-ready a Component or Api is. A closed set: experimental, beta, production, deprecated, retired.                                                                        |
| **QualifiedName**         | `namespace/name`, unique per type. The human-facing identity of every Catalog entity.                                                                                                 |

### The two bases

Four types derive from `CatalogEntity`. `Api` derives from `VersionedCatalogEntity<ApiSpecVersion>`,
because an Api's specification is a contract whose earlier versions stay worth reading — a consumer
integrated against version 1 needs to see what it agreed to after version 2 lands.

Both implement `ICatalogEntity`, so a caller listing the catalog does not need to know which base a
type uses.

### A Component's type is its Blueprint

`Component.BlueprintId` and `Resource.BlueprintId` are required. Neither carries a free-form type
slug.

A type is only worth recording if something can act on it, and a slug cannot be acted on: `"service"`
tells the platform nothing it can build, provision, or validate against. A Blueprint declares the
shape, the inputs, and the execution surface. So the blueprint *is* the type, in the only sense the
platform can use.

This names the logical Blueprint, never one of its versions. Which version runs is a per-environment
answer on `WorkloadInstance.Desired`; pinning a version here would assert that a component deploys
identically everywhere, which makes progressive delivery inexpressible.

Naming the Blueprint here is what makes *how* a thing is realised the blueprint's own business. There
is no separate table saying which blueprint a `postgres/small` need resolves to per class of environment:
the entry names its blueprint, the blueprint's parameters decide what `small` means, and what the
environment contributes is the wiring facts it publishes
([ADR005](../../architecture-decisions/adr005-delivery-model.md)).

Because a Component cannot load the Blueprint aggregate, the caller passes the blueprint's type
alongside its id and the aggregate rejects a mismatch. Without that check a resource blueprint could
be attached to a component and every deployment built from it would run the wrong blueprint.

### Why BusinessDomainType and LifecycleStage are closed

Both gate behaviour.

Governance policies match on lifecycle, so a component tagged `Production` against a policy scoped to
`production` would leave the guardrail looking configured and enforcing nothing. Nesting is validated
against `BusinessDomainType` — a parent must be strictly broader than its child — so a typo would let
an invalid hierarchy through rather than merely mislabel a domain.

Two consequences of strictness. `Capability` is the ladder's last rung, so it parents nothing, by
arithmetic rather than a separate rule. And peers are rejected as well as inversions: two business
areas nested one inside the other would express containment the type already claims to express,
leaving the tree's depth meaningless.

---

[Domain index](../README.md) · [Catalog — Structural Model](./structural-model.md) →
