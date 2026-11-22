---
id: adr-016
title: "ADR016: Portal Presentation Modules"
# prettier-ignore
description: Architecture Decision Record (ADR) for how the Portal is partitioned — by audience rather than by bounded context — and for what an entity page answers itself versus what it links out to.
---

## Context

[ADR002](./adr002-system-design.md) settles what the Portal is: the user interface, holding no store
and making no decision. It says nothing about the Portal's internal shape.

The Orchestrator is organised by **module** — Catalog, Delivery, Governance, Infrastructure,
Organization ([ADR003](./adr003-domain-modeling.md)). That grouping is by invariant boundary: what
changes together, and which aggregate enforces which rule. It is the right cut for a write model.

The obvious thing for the Portal to do is mirror it, one folder per module. That is the cheap choice,
and it fails against the two principles the platform exists to deliver.

**Golden paths and reduced cognitive load are claims about aggregation.** A developer's real question
is "is my service healthy in staging, and why did last night's deployment not go out?" Answering it
from a module-mirrored UI means visiting Catalog for the component, Delivery for the workload instance
and the deployment, Infrastructure for the execution target, and Governance for the policy that
refused it. Four places, joined by the reader — which is the work the platform promised to
absorb.

The domain has already drawn the seam that matters. `InstanceSpec` is developer-owned intent and
`Environment` is the platform-owned place it lands in
([ADR005](./adr005-delivery-model.md)): two aggregates in one module,
distinguished by who is accountable. The audience axis exists in the model; it is just not what the
model groups by.

---

## Decision

The Portal is partitioned by **audience**, the Orchestrator stays partitioned by **invariant**, and
the two are different cuts that are not required to agree.

### Three modules, named for who arrives at them

| Module         | Whose question it answers                               | Browses                                                                                                                   |
|----------------|---------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------------|
| `Workspace`    | A developer, about software they own                    | BusinessDomains, SoftwareSystems, Components, Apis, Resources                                                             |
| `Platform`     | A platform engineer, about the estate everyone lands on | WorkloadInstances, Environments, Blueprints, ExecutionTargets, PlacementRules, Artifacts, Credentials, Policies, AuditLog |
| `Organization` | Anyone, about who may do any of it                      | Users, Groups, Roles, ServiceAccounts                                                                                     |

Workflows, spec versions and environment instances are never browsed as a population: each always belongs to
something, and is reached from that thing's page. Releases and environment instances have entity types, marked as
not browsable, so links and breadcrumbs agree.

The mapping to domain modules is many-to-many. Catalog lands wholly in Workspace; Infrastructure and
Governance wholly in Platform; Delivery splits.

```mermaid
graph LR
    subgraph Domain["Orchestrator Modules — grouped by invariant"]
        Cat["Catalog"]
        Del["Delivery"]
        Inf["Infrastructure"]
        Gov["Governance"]
        Org["Organization"]
    end

    subgraph Portal["Portal Modules — grouped by audience"]
        Work["Workspace"]
        Plat["Platform"]
        POrg["Organization"]
    end

    Cat --> Work
    Del --> Work
    Del -.->|"WorkloadInstance, Environment"| Plat
    Inf --> Plat
    Gov --> Plat
    Org --> POrg
```

### The mapping is declared once

`EntityTypes` in `Lembos.Portal.Components/Shared` is the single table saying which aggregate is
browsed under which module, under what label, icon, route, and read permission. Nothing re-derives it
per page.

Re-derived per page, the two cuts disagree silently: one screen files a component under Workspace and
the next builds a link to `/platform/components`, and neither is wrong enough to be reported.

### Placement never implies permission

An entity type's `ReadPermission` names the permission the contract itself checks, and stays named after the
domain module — `CatalogComponentsRead`, `DeliveryEnvironmentsRead`. It is not derived from the
presentation module the type is browsed under.

`WorkloadInstances` is the worked case: it sits under `Platform` and the schema gates it on
`automation:workflows:read`. A rail entry gated on the module's "natural" permission would offer a link that
answers *you may not view this*.

### The entity page answers; the module browses the population

**A detail page answers everything about the thing in front of the reader, whichever module owns the
population the fact comes from. It links out for the population itself.**

The test: *would the reader have to make a platform-level decision to use this?* If no, it renders
inline. If yes, it is a link.

A component's page carries its spec, its effective configuration, where it is running and how that
differs from what was asked for, what was deployed, and what was promoted — none of which are Catalog
aggregates. It does not carry a blueprint browser, a target picker, or the policy list.

What is embedded is **the resolved answer and its provenance, not the inputs it was resolved from**.
Configuration merges five layers, broadest to narrowest; the page shows the effective value per
environment with each traceable to the layer that won. Placement shows "runs in environment E, slot
S, on target X — admitted by rule Y", with the governing rule and the environment instance carrying
the binding as links. Rendering five stacked layers, or the rule list, re-imposes the join this
decision removes.

### A link out is anchored, and comes back

A deep link lands pre-filtered on the entity it was followed from, and offers the way back. An
unfiltered estate list reached from a component page has not reduced the reader's work; it has
relocated it and added a search.

### A second entry is earned by a second question, never by a second audience

One aggregate may be browsed in two modules only when the two screens answer genuinely different
questions. `WorkloadInstance` is the only case: a developer asks "where is my service running",
answered on the component's page, and a platform engineer asks "what has drifted anywhere", which is
only legible across the whole population.

Where the question is the same and only the audience differs, there is **one** screen, and what varies
is which affordances it offers — decided per action by `PermissionView` against the permission the
contract declares, never by which module the page sits in.

**An aggregate is browsed where its owner is, not where its readers are.** `Environments` is the case
worth stating, because the pull towards Workspace is strong and wrong. An environment is versioned and
platform-owned ([docs/domain/delivery/README.md](../domain/delivery/README.md)), and no authoring act on it
belongs to a developer. A developer only picks an environment, through a link from their component's page, so
`Workspace` carries no environment entry at all.

### Scope

This decision governs presentation only. It changes no aggregate, no permission and no field of the schema. A
Portal module is a folder and a route prefix, and the Orchestrator has no notion of one. The model is described by
[ADR003](./adr003-domain-modeling.md)'s modules and [docs/domain](../domain).

---

## Consequences

### Positive

- The developer's first question is answered on one page, without knowing which bounded context each
  fact came from.
- The domain model is free to be shaped by invariants alone, rather than doubling as a navigation
  hierarchy.
- A contributor picking up a slice knows where it goes from one table, and a type with no page behind its route
  fails a test (`EntityTypeRouteTests`) rather than shipping as a broken link.
- Renaming or re-homing a presentation module is a Portal-only change.

### Negative

- **There is a mapping to maintain**, with no compiler to keep it honest against intent. Nothing
  prevents a new aggregate being filed under its domain module out of habit, which brings the identity
  mapping back one row at a time.
- **A contributor must keep two cuts in mind at once.** A contributor reading `Delivery` in the
  Application layer and finding its screens under two Portal modules needs this document, and will
  look for it only after being confused.
- **The entity page is under permanent pressure to become an everything-page.** Every aggregate that
  gains a relationship to Component is a candidate tab, and the answer-versus-population test is a
  judgement call each time.
- The estate views and the entity views read the same rows through different framings, so a
  vocabulary or status mapping that is duplicated rather than shared will eventually disagree.

---

← [ADR015: Releases](./adr015-releases.md) · [Index](./README.md) · [ADR017: Portal Page Conventions](./adr017-portal-page-conventions.md) →
