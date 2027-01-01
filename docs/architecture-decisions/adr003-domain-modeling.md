---
id: adr-003
title: "ADR003: Domain Modeling"
# prettier-ignore
description: Architecture Decision Record (ADR) for the domain-driven design building blocks Lembos uses, and for the CQRS split in the Application layer.
---

## Context

Aggregates across the platform need shared building blocks for identity, audit, ownership, and
change notification. Without them, every aggregate invents its own.

---

## Decision

### Modules and bounded contexts

A **Module** is a namespace grouping. It has no consistency guarantee. Lembos has six:
[Catalog](../domain/catalog/README.md), [Organization](../domain/organization/README.md),
[Infrastructure](../domain/infrastructure/README.md), [Delivery](../domain/delivery/README.md),
[Governance](../domain/governance/README.md), and [Automation](../domain/automation/README.md).

A **bounded context** is the consistency boundary. Here that is the aggregate, not the module.
`Component`, `SoftwareSystem`, `BusinessDomain`, `Api`, and `Resource` are five bounded contexts
inside the Catalog module.

These are two different lines. Code can cross the aggregate boundary while staying inside one
module.

### Aggregate roots

An aggregate is a cluster of entities and value objects kept consistent as a unit. The root is the
only member other code may hold a reference to, and it enforces the cluster's invariants.

This is enforced structurally: `IRepository<T>` is constrained to `where T : IAggregateRoot`. A
non-root entity cannot be loaded or saved on its own.

### Entity types

Entities build on a small hierarchy rather than reimplementing identity, audit, and ownership:

| Type                                            | Adds                                                                                                   |
|-------------------------------------------------|--------------------------------------------------------------------------------------------------------|
| `Entity`                                        | `Guid Id`, a domain-events collection, identity-based equality                                         |
| `AuditableEntity<TCreator>`                     | `CreatedAt`/`CreatedBy`, `LastModifiedAt`/`LastModifiedBy`, and a `ConcurrencyToken` bumped by `Touch` |
| `OwnedEntity<TCreator, TOwner>`                 | `OwnerId`/`Owner` and `ChangeOwner`, with an `OnOwnerChanged` hook                                     |
| `CatalogEntity`                                 | A `QualifiedName` and `CatalogMetadata`, for Catalog aggregates only                                   |

`SeedWork` holds the first three and the interfaces beside them. The versioned layers are
[ADR004](./adr004-versioned-building-blocks.md)'s.

An aggregate that can be archived and restored also implements `IArchivable`, which says only whether it
is archived right now; each type keeps the fact in its own status, and the activity map
([ADR013](./adr013-observability.md)) reads it before and after a commit to tell a row leaving the
active population from a row merely changing. A guard test holds that every aggregate with an `Archive`
implements it.

Two entities are equal only when they are the same type with the same non-empty `Id`. Fields are
never compared.

Catalog has two bases: `CatalogEntity` for types with no versioned content, and
`VersionedCatalogEntity<TVersion>` for `Api`. A class may have one base, so the shape they share
lives in `CatalogMetadata` and both bases delegate to it.

### Value objects

A value object has no identity. It is immutable and equal to any instance with the same attributes,
compared through `GetEqualityComponents()`. Use one when two instances with identical attributes are
interchangeable and nothing tracks a single instance's lifecycle.

They do three jobs:

- **Plain data** — `EntityLink`, `SlotDimension`, `SecretReference`. Validated fields, open set.
- **Closed sets** — `LifecycleStage`, `EnvironmentStage`, `PolicyFact`, `Permission`,
  `BusinessDomainType`. A private constructor and a fixed set of static instances, or an enum where
  nothing needs parsing. A value in hand is valid by construction. Used where a typo would disable
  behaviour silently instead of failing.
- **Structural comparison** — `DesiredState`, `ObservedState`, `CatalogMetadata`.
  Equality is the mechanism behind drift detection, diffing, and content hashing, so what
  `GetEqualityComponents()` includes is a design decision.

**A value with one shape per type is a `PolymorphicValueObject<TType>`**: an abstract record per concept, and a sealed
record per value of its closed `TType`, each holding only the fields its type has — a blueprint's tool, a policy rule
and a value's expression among them. The base holds one thing, the discriminator `Type`. Guard tests hold every union
they find to three rules:

- exactly one variant per value of `TType`, its `Type` a constant of its own;
- one public constructor, every parameter naming a property of the same type, so a variant is rebuilt from what it
  says of itself. The exception is a closed set it holds, such as `PolicyFact`, which is read back through its own
  `Parse`;
- an object type per variant, implementing the union's interface, in the published schema
  ([ADR009](./adr009-api-surface-and-service-defaults.md)).

Where several variants hold the same things, an abstract record between the union and them holds those things, and a
reader that does not care which variant it has asks that record rather than a variant's name. `ModuleTool` is the
case: it holds what Terraform and OpenTofu share.

**An aggregate whose type decides what it holds is a type per value as well.** `Blueprint` is abstract, with
`EnvironmentBlueprint` and an abstract `WorkloadBlueprint` (`ComponentBlueprint`, `ResourceBlueprint`) beneath it, and
its versions mirror it. Each has only the commands and content its type has, so a component has no slot level to
refuse. A command for one type refuses another in the words of that type's own rule. EF keeps each hierarchy in one
table, told apart by the type (TPH), and the schema serves the versions as an interface with a type each (ADR009).

**A value with a type each stays a value, even where its types would want columns of their own.** EF keeps a hierarchy
in one table for entities alone — an owned or complex type cannot inherit — so a table per union would give each value
an id that means nothing, a copy for every owner, and a column for its place in a list. A policy version's rules are the
case: a rule has no identity, is compared by everything it says, and is always read whole with its version, so its
types are records in the version's JSON columns.

Every union is stored by one converter: its `type`, then what its constructor takes, read back through that
constructor so its rules are checked again on every read. What a variant works out is never stored. Equality is the
record's own, over every field; a field compared otherwise, such as a list, gets an explicit `Equals`. A property with
a rule has no setter, so `with` cannot get past the constructor's checks. A small key such as `TargetKey` is a record
class rather than a struct, so no default exists that nobody constructed.

A classification is always named `Type` (`BlueprintType`, `EnvironmentType`), and a property holding one is named for
it (`Blueprint.ToolType`), so it is never read as the record it classifies. "Kind" is never used for this idea, from
the aggregate through the schema, the token claims and URL parameters to the Portal's labels, so one idea has one word.
Kubernetes' `kind:` is a different idea and keeps its own word.

### Construction

There is no Factory type. Each aggregate's constructor validates its own invariants and returns a
ready aggregate.

Two patterns supplement it, both for seed data with well-known ids. A static `CreateSeeded` takes a
reserved id (`Role`, `Group`, `User`, `Policy`, `PlacementRule`). A `Materialize` method on a
seed-definition record handles seeding that takes more than one step — creating a `Policy` and
publishing its first version, for example — so a seeder cannot leave behind an aggregate that
exists and decides nothing.

### Ids are assigned by the domain

Every aggregate and child entity sets its own `Id` in its constructor, and the store never generates one. A
store-generated key would make EF treat a child that already has a key as an existing row, and issue an update that
changes nothing. Publishing a second version of a live versioned aggregate would then fail. An id known before the
save also lets a command return it and lets other rows in the same unit of work point at it.

### Value objects are never shared

A convenience value such as `ObservedState.Nothing`, `PolicyScope.Everything`, `WorkloadSelector.Any` or
`CatalogMetadata.Empty` is a property that returns a new instance each time, never a shared static. These values read
and compare as constants, but two aggregates holding the *same* instance corrupt each other, because nothing can tell
which owner a change belongs to. A static field is the obvious way to
write that mistake, so none exists.

### Domain services

Behaviour belongs on an aggregate first. A domain service is introduced only when an operation
belongs to no single aggregate.

A domain service is stateless: the same input gives the same output, with no field carrying state
between calls. That is what lets a handler call it without worrying about ordering.

The domain services decide reach (`OwnershipAuthority`), admission (`PlacementResolver`), which `(environment, slot)` cells a
published spec version asks for (`DeliveryResolver`, which calls `PlacementResolver` rather than repeat its
precedence), the inputs one cell runs with (`InputResolver`, over the reference vocabulary of
[ADR014](./adr014-input-provenance.md)), and which execution target a level's tool works against
(`ToolTargetResolver`, [ADR011](./adr011-execution-targets.md)).

Each is a static class taking already-resolved data rather than an injectable service taking
repositories. A domain service must not reach for persistence, so the Application layer performs the
lookups and passes the results in — the same way `Group.ChangeParent` receives an ancestor chain
rather than fetching one.

That test is also what keeps things out. Suggesting a release graph for a draft spec version reads
environments, stage orders and policies to decide its own inputs, so it is an application-layer
service rather than another domain service, however much it looks like one.

A rule a polymorphic value carries is asked of the value rather than switched on outside it: what a blueprint's tool
runs under and what it needs of an environment are members of its record, so neither a handler nor a domain service
tells a module from a chart.

### Domain events

A domain event records something the business cares about, named in the aggregate's language:
`ComponentSoftwareSystemChangedDomainEvent`, not `ComponentSoftwareSystemIdFieldUpdated`.

Every `IDomainEvent` is persisted as an audit entry whether or not anything reacts to it — except progress. An event
marked `IProgressEvent` records a machine working through what somebody already asked for — a group reached and
ended, its steps starting and finishing, a step's transcript removed — and is announced and read by the trigger
map like any other, but writes no entry: the aggregate holds that progress itself, and written to the trail it buried
what was asked, decided and how it ended. A fact somebody would ask the trail about is never progress.

Every event also says what happened: `Describe()` returns one sentence from the facts it carries, without the actor
or the time, and the entry stores it beside the payload. It is written once, never recomputed — an entry is
evidence, and says what was said then in the words of then, where a payload read back later may be of a type
renamed since. The entry also stores what the entity was called, so the trail names a thing after it is renamed
or gone, and names as its actor the principal that made the request rather than whoever last modified the
aggregate — so a group execution's entries name the Execution Agent for what it reported and the person for what
they asked. A change a service account made for a person names both: the person as the actor, and the account beside them
([ADR006](./adr006-three-layer-authorization.md)).
The wording rules are in the [code conventions](../code-conventions.md#an-event-says-what-happened).

The payload is the event's own fields as JSON, with **enums written by name, never by number**. An entry is kept for
a year or more, and an enum can be renumbered in that time. With numbers, an old entry would then read as a different
member from the one it recorded, and nothing would report it. Reading refuses numbers, so an entry written another way
fails instead of being misread. Most events carry a closed set as a string already, so this matters for the ones
that carry an enum. Temporal payloads and the trigger table are written the same way
([ADR007](./adr007-execution-and-synchronization.md)).

The trail is bounded. Entries older than an age the operator sets — a year by default — are removed, except each
entity's newest few, so a quiet entity keeps its history ([Audit retention](../platform-configuration.md#audit-retention)).
Workflows, their group executions and artifacts get no such floor: each is finished history, and between them they are
most of the trail. The Orchestrator decides what is due, and each batch it removes leaves an entry saying how many went
and under which cutoff, so the trail says where it starts. The default is a year rather than the ninety days a
transcript is kept ([ADR013](./adr013-observability.md)), because an entry is evidence of who changed what, and the
questions it answers come with access reviews and audits, not with incidents.

Events are a record of what happened, not a second store of current state. Aggregates remain the
source of truth. The platform is not event sourced.

Each event is read twice inside the same `SaveChangesAsync`: once to write its audit entry, and once
to decide whether it obliges background work. Neither reading makes it a message. Nothing subscribes
to it and no handler runs on it. Both readings produce rows in the same transaction as the change
itself.

### Application layer: CQRS

Writes and reads take different paths.

A command loads the target aggregate through its repository, calls a domain method that enforces
invariants and produces domain events, and persists through the unit of work. Domain events are only
produced on this path.

A **projection** query — a list, a detail page — never touches an aggregate. It reads through a
read-store port shaped for the caller, free to project data without pressuring the write model's
invariants.

An **analysis** query — a delivery plan, a release walk, a slot drain plan, a version's impact — asks
a question whose answer is a domain rule, and answers it by loading the aggregates and asking them.
Reimplementing the rule over projected rows would be a second definition of it
([ADR008](./adr008-orchestrator-application-layer.md)). Such a query loads aggregates read-only, raises
no event and commits nothing; the unit of work only ever commits for a command.

---

## Consequences

### Positive

- Identity, audit and ownership are written once in shared base classes.
- Every aggregate gets an audit trail without its own persistence code, and every entry reads as a sentence a
  person understands without opening its payload. The entry names the thing and the person who asked, even after a
  rename.
- The trail's size is bounded by an age and a floor the operator sets, and its own entries say where it starts.
- Renumbering an enum never changes what an old entry says.
- Read models are shaped for their callers without round-tripping through write invariants, and a question whose
  answer is a domain rule has one definition.
- A union cannot gain a variant that skips the store or the schema: the guard tests find it.
- A domain service is a function of plain data, so it is tested without a database.

### Negative

- **Renaming an enum member changes what old entries can be read as.** An entry that holds the old name no longer
  reads back as its event type, so a rename has to keep the old name readable for as long as the trail keeps
  entries that use it.
- Moving an aggregate between tiers of the entity hierarchy is a real migration, not a toggle.
- Keeping domain services stateless pushes lookups onto the caller, so a handler that assembles the
  wrong inputs gets a confidently wrong answer. No service can verify that a supplied ancestor
  chain or candidate set is complete.
- A read model can drift from what the write model enforces, exposing a shape the aggregate would
  never allow.
- Analysis queries load whole aggregates, which costs more than a projection, and they go through the same
  repository interfaces commands use, so "read-only" is a convention rather than a type.
- An entry's sentence is frozen. A wording improved later improves only new entries.
- Retention removes evidence. An organisation that must keep a trail longer than a year sets a longer age, or zero,
  and the trail then grows with every commit. Archiving entries elsewhere before they go is not built.

---

← [ADR002: System Design](./adr002-system-design.md) · [Index](./README.md) · [ADR004: Versioned Building Blocks](./adr004-versioned-building-blocks.md) →
