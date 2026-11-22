---
id: adr-004
title: "ADR004: Versioned Building Blocks"
# prettier-ignore
description: Architecture Decision Record (ADR) for representing every building block as a logical entity plus immutable versions, and for the two shared identity types that make those versions referenceable.
---

## Context

The platform records intent and converges reality onto it. Both halves depend on being able to name a
specific version of a thing and have that name keep meaning the same thing.

A deployment must be reproducible: replaying it a month later has to give the same result, so the
blueprint, the input values, and the artifact must still be what they were. A release must be
promotable: what was verified in staging has to be provably what reaches production. Environments
must be able to differ — staging one version ahead, a canary slot on a newer artifact, a region on
an older blueprint — because that difference is what progressive delivery is.

None of that works if a building block has one current state. Each needs a history, and each place
the block is used needs to pin a point in it.

Many things need this and have nothing else in common: blueprints, API contracts, governance rules,
instance specifications, environments. Left alone each would grow
its own notion of a version.

---

## Decision

### A building block is a logical entity plus immutable versions

Every versioned thing splits in two:

- The **logical entity** is what everything else names. It is stable, owned, and carries identity and
  lifecycle. It never carries content.
- A **version** is what an instance pins. It carries content, immutable once published.

That split is what lets two environments run different versions of the same block: the name is
shared, the pin is not.

Both halves live in `Domain/Versioning`, not `SeedWork`: what Draft, Deprecated and Withdrawn mean is a rule of
the platform's, and `SeedWork` holds only building blocks that state none. One word names the pinned half
everywhere — a version — from the classes to the API. The mechanism is three layers:

| Type                                            | Holds                                                                                                  |
|-------------------------------------------------|--------------------------------------------------------------------------------------------------------|
| `IVersion`                                      | Numbered within its owner: owner id, `Sequence`, created at and by. Only the owner assigns the number. |
| `VersionedEntity<TCreator, TVersion>`           | Its versions, the next number, find by id or sequence, the latest. No lifecycle, and not owned.        |
| `PublishableEntity<TCreator, TOwner, TVersion>` | This decision's lifecycle over `VersionEntity`s, unique tags, `LatestPublished`, and the owner.        |

`Blueprint`, `Api`, `Policy`, `Environment`, and `InstanceSpec` derive from `PublishableEntity`, and their
versions from `VersionEntity`. One mechanism, so "which version is in effect" is one question. The numbering is
kept apart from the lifecycle so an entity whose versions are not published can number them the same way.

### One status machine: Draft → Published → Deprecated → Withdrawn

The important distinction is Deprecated versus Withdrawn.

A **deprecated** version stays resolvable. Anything pinned to it keeps working; it is just never
handed out as a default again. Deprecation is a recommendation, so a platform team can discourage a
blueprint version without breaking the environments already on it.

A **withdrawn** version must not be used. Anything still pinned to it is a finding.

**Draft** lets a version be reviewed or probed before anything pins it. A blueprint version's
artifact can be checked for reachability and a contract can be designed without becoming live.

Every version records who started it and when, who published it and when, and why it was deprecated or withdrawn. The
API serves them as the version's `audit` (`VersionAudit`), its people named, which is what a list of versions says of
each beside where it is in use.

### Content is immutable after publish; observations are not

`VersionEntity` separates two sets of fields, and subclasses guard the first with
`EnsureContentMutable`:

- **Content** — artifact source, input values, spec body — is writable only while `Draft`. That
  is what makes a pin mean something: an instance pinned to version 5 resolves to the same bytes
  every time.
- **Observations** the platform records about a published version — whether its artifact is
  reachable, what digest it resolved to — stay writable. They describe the world rather than the
  version, and the versions worth probing are the published ones something may be pinned to.

A content hash is set when content is finalized, so "did this change" is answerable without comparing
fields.

### "Which version is in effect" is a per-instance answer

`WorkloadInstance.Desired` pins one blueprint version, one artifact, the instance spec version the intent
came from, and the environment version it runs in. One answer per environment and slot.

Keeping that answer off the version is what lets the same spec be at version 5 in staging and version 7 in
production at the same time.

The environment is versioned the same way. `Environment` accumulates `EnvironmentVersion`s and
`SlotInstance.Desired` pins one per slot.

### Two shared identity types

**`EntityRef`** — `{type, id}` — is how one aggregate points at another. A shared type means such
references can be compared, indexed, and validated one way.

The type segment is validated for shape (kebab-case), never for membership in a closed set. A closed
set would have to live in `SeedWork` and name every type in every module, which is the coupling
modules exist to prevent.

**`QualifiedName`** — `{namespace, name}`, rendered `namespace/name` and unique per type — is the
human-facing identity of a named aggregate. The namespace is what makes team-scoped naming work: two
teams can both own an `api-gateway`.

Both segments follow DNS-label rules — lowercase alphanumerics and hyphens, 63 characters — because
these names end up in Kubernetes object names, DNS subdomains, and URLs. Validating at construction
keeps an unusable name from reaching the store and failing later during provisioning.

### Closed sets where a typo would silently disable behaviour

A value that **gates behaviour** is a closed set ([ADR003](./adr003-domain-modeling.md)), checked for membership
rather than shape. A policy scoped to `production` needs the stage spelled one way, or the guardrail looks configured
and enforces nothing — worse than no guardrail, because someone believes they are protected. `BusinessDomainType`
closes for the same reason: nesting is validated against it, so a typo would let an invalid hierarchy through.

There is a third answer besides closed set and free slug, and it is the right one for a component's
type: name the thing that defines it. `Component.BlueprintId` and `Resource.BlueprintId` are required
references, not labels. A slug like `"service"` describes; a `Blueprint` declares a shape, inputs,
and an execution surface, so it can be acted on.

### Relation to other decisions

`VersionedEntity` extends the entity hierarchy in [ADR003](./adr003-domain-modeling.md), so a versioned block gets its
audit trail from the same base. `EntityRef` and `QualifiedName` are value objects in that decision's sense, so two refs
to the same thing are interchangeable and safe to store denormalised.

---

## Consequences

### Positive

- One answer to "which version is in effect here", whatever the building block.
- Per-environment and per-slot versions are expressible, which progressive delivery requires.
- A published version cannot change under anything pinned to it, so deployments are reproducible and
  promotion claims are trustworthy.
- Every versioned thing gets a review point, because Draft is part of the shared machine.
- Content hashes make change detection cheap and exact.
- A platform team can discourage a version without breaking what runs on it, because deprecation is not withdrawal.

### Negative

- A class has one base, so some shape is written twice. `Api` needs both the Catalog shape and the versioning
  machinery, so `CatalogEntity` and `VersionedCatalogEntity<TVersion>` both exist, and `PublishableEntity` repeats
  the owner members of `OwnedEntity`. The copies are thin delegation, but a third versioned Catalog type would make
  this worth revisiting.
- Publishing is distinct from creating, so a caller that creates a version and forgets to publish it
  has built something that resolves to nothing. The `Materialize` helper on seed definitions exists
  because that mistake is easy to make.
- Closing `EnvironmentStage` and `LifecycleStage` makes adding a stage a code change.
- Immutability pushes correction into republication. Fixing a typo in a published blueprint version
  means publishing a new one.

---

← [ADR003: Domain Modeling](./adr003-domain-modeling.md) · [Index](./README.md) · [ADR005: The Delivery Model](./adr005-delivery-model.md) →
