# Architecture Decision Records

Every significant decision about how Lembos is built is recorded here, in the format
[ADR001](./adr001-add-adr-log.md) establishes. A record states the forces in play, the decision, and what
it costs — including the parts that are inconvenient.

**Each record describes the decision in force, as the code implements it**, and is rewritten when the decision
changes ([ADR001](./adr001-add-adr-log.md)). Records are grouped by subject rather than by number.

Start a new record from [`adr000-template.md`](./adr000-template.md).

---

## Foundations

| #   | Record                                                            | Settles                                                         |
|-----|-------------------------------------------------------------------|-----------------------------------------------------------------|
| 001 | [Architecture Decision Record (ADR) log](./adr001-add-adr-log.md) | That decisions are recorded, rewritten in place, and where      |
| 002 | [System Design](./adr002-system-design.md)                        | Which services exist, what each owns, where business rules live |

## Domain model

| #   | Record                                                             | Settles                                                                                       |
|-----|--------------------------------------------------------------------|-----------------------------------------------------------------------------------------------|
| 003 | [Domain Modeling](./adr003-domain-modeling.md)                     | DDD building blocks, domain services, and projection versus analysis queries                  |
| 004 | [Versioned Building Blocks](./adr004-versioned-building-blocks.md) | Logical entity plus immutable versions; `EntityRef` and `QualifiedName`                       |
| 005 | [The Delivery Model](./adr005-delivery-model.md)                   | Four phases, the spec version as the delivery decision, intent versus admission, slots, drift |
| 006 | [Three-Layer Authorization](./adr006-three-layer-authorization.md) | Permissions, ownership reach, and policy conditions                                           |
| 014 | [Input Provenance](./adr014-input-provenance.md)                   | Who supplies each input, the closed vocabulary values use, configuration and secrets          |

## Platform services

| #   | Record                                                                                   | Settles                                                                              |
|-----|------------------------------------------------------------------------------------------|--------------------------------------------------------------------------------------|
| 007 | [Execution and Cross-Service Synchronization](./adr007-execution-and-synchronization.md) | Temporal, the trigger table, and triggers handled in-service                         |
| 008 | [Orchestrator Application Layer](./adr008-orchestrator-application-layer.md)             | Contracts, mediator, pipeline, and the read/write split                              |
| 009 | [API Surface and Service Defaults](./adr009-api-surface-and-service-defaults.md)         | One GraphQL schema as the published artifact; shared host packages                   |
| 010 | [Directory-Sourced Onboarding](./adr010-directory-sourced-onboarding.md)                 | Where the platform learns who its people are                                         |
| 019 | [Notifications](./adr019-notifications.md)                                               | Which events notify whom, the inbox, and settling what was answered                  |
| 020 | [Webhooks and the Event Catalog](./adr020-webhooks-and-the-event-catalog.md)             | A group's webhooks, the published event catalog, and how an event is signed and sent |

## Execution and delivery

| #   | Record                                                                                 | Settles                                                                                                                                                  |
|-----|----------------------------------------------------------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------|
| 011 | [Execution Targets](./adr011-execution-targets.md)                                     | Registered and generated targets, credentials, and how work finds its target                                                                             |
| 012 | [Workflows](./adr012-workflows.md)                                                     | Work laid out when it is made, a group execution per group and attempt, the tool chosen by the blueprint, approval, cancel, Terraform, OpenTofu and Helm |
| 013 | [Observability](./adr013-observability.md)                                             | Watching what changes: transcripts streamed and kept in a store read by range, entity activity on every commit, one stream per key per pod               |
| 015 | [Releases](./adr015-releases.md)                                                       | The release graph of environments, and a release as one workflow with an entry and an exit gate per environment                                          |
| 018 | [Connection Checks and Source Access](./adr018-connection-checks-and-source-access.md) | Checking what the platform must reach, the publish gate, and credentials that say what they are for                                                      |

## Portal

| #   | Record                                                                                   | Settles                                                                                             |
|-----|------------------------------------------------------------------------------------------|-----------------------------------------------------------------------------------------------------|
| 016 | [Portal Presentation Modules](./adr016-portal-presentation-modules.md)                   | Partitioning by audience rather than by bounded context                                             |
| 017 | [Portal Page Conventions](./adr017-portal-page-conventions.md)                           | What every page must do so a screen cannot misrepresent the server                                  |
| 021 | [Documentation from Team Repositories](./adr021-documentation-from-team-repositories.md) | An entity's documentation read from its repository, kept as a snapshot, searched, and rendered safe |

---

## Related

- [Domain model documentation](../domain/README.md) — the modules as they stand. ADRs record *why*; those
  documents record *what*.
- [LEPs](../../leps/README.md) — work that is proposed, or designed and not yet built.
- [What Lembos Does](../features.md) — the capabilities the records above give their shape to.

---

[ADR001: Architecture Decision Record (ADR) log](./adr001-add-adr-log.md) →
