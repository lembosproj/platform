---
id: adr-002
title: "ADR002: System Design"
# prettier-ignore
description: Architecture Decision Record (ADR) for the runtime components that make up Lembos and the responsibility boundary between them.
---

## Context

What the platform manages, who may change it, and how work is carried out all depend on knowing which
services exist and what each one owns.

Lembos is not one deployable. It is a small set of independently deployable services with
non-overlapping responsibilities, plus a durable execution engine that carries work between them.

---

## Decision

### Orchestrator API

The control plane. It owns platform business state: every aggregate the platform models. It accepts
intent, checks permissions, evaluates policy, and is the only service that writes platform business
state. It is exposed as one GraphQL endpoint ([ADR009](./adr009-api-surface-and-service-defaults.md)).

The boundary is drawn around the category of state rather than a list of aggregates, so adding an
aggregate does not reopen this decision.

### Identity Server

The OIDC provider. It owns accounts, credentials, sessions, and the claims in the tokens it issues, and
is the only service that writes them. Neither it nor the Orchestrator reaches into the other's store.

### Portal Web App

The user interface. The Portal has no business store and makes no business or authentication decision.
It calls the Orchestrator for platform data and Identity for authentication, like any other client, and
keeps only what a client needs — its session tickets and Data Protection keys, in Redis.

### MCP Server

Where a person's AI tool connects ([ADR009](./adr009-api-surface-and-service-defaults.md)). It offers the public API's
queries as tools and sends each call to the Orchestrator for that person, through the AI Agent Runner
([ADR006](./adr006-three-layer-authorization.md)). It has no store and makes no decision of its own. An installation
can run without it.

### Temporal Server

The durable execution engine. Long-running and cross-service operations run as Temporal workflows,
hosted by a worker rather than by any service ([ADR007](./adr007-execution-and-synchronization.md)).
Temporal is infrastructure: it carries starts, retries and history, and decides nothing.

### Platform Worker

Hosts the platform's own workflow families, one worker per task queue. A worker declares its queue and its account,
and composes the registrations of the workflows and tools that run there, each kept in its own folder:

| Queue                      | Serves                                                                                                                 |
|----------------------------|------------------------------------------------------------------------------------------------------------------------|
| `directory-sync`           | Reads the external directory ([ADR010](./adr010-directory-sourced-onboarding.md))                                      |
| `identity-sync`            | Pushes users and roles the Orchestrator owns into Identity                                                             |
| `execution`                | The tool-neutral halves of instance step groups ([ADR012](./adr012-workflows.md)), checks, inspects and sweeps         |
| `execution-modules`        | Terraform and OpenTofu tool activities                                                                                 |
| `execution-helm`           | Helm tool activities                                                                                                   |
| `execution-modules-checks` | Check steps the module fleet answers ([ADR018](./adr018-connection-checks-and-source-access.md))                       |
| `execution-helm-checks`    | Check steps the Helm fleet answers                                                                                     |
| `drift`                    | The drift sweep, which starts a drift check at each live placement that is due ([ADR005](./adr005-delivery-model.md))  |
| `notifications`            | Notifications and webhooks ([ADR019](./adr019-notifications.md), [ADR020](./adr020-webhooks-and-the-event-catalog.md)) |

Each worker runs as its own service account, so hosting them together does not pool their authority,
and a deployment may run any subset of workers per process. The Worker holds no database connection and
no privileged path into any application layer: it changes state only through the public APIs, as an
authenticated caller.

### The development gateway

`Lembos.AppHost.Proxy` is a YARP host in front of the browser-facing services, one hostname per
service. It terminates TLS and forwards by host; it authenticates nobody. It exists so that OIDC
issuers, redirect URIs and CORS origins are constants rather than ports that change per run — the same
constants an ingress would produce.

---

## Topology

```mermaid
graph
  Portal["Portal WebApp"]
  Orchestrator["Orchestrator API"]
  Identity["Identity Server"]
  Mcp["MCP Server"]
  Worker["Platform Worker"]
  Temporal["Temporal Server"]

  Portal -->|GraphQL| Orchestrator
  Portal -->|OIDC| Identity
  Mcp -->|GraphQL| Orchestrator
  Mcp -->|"token exchange"| Identity
  Orchestrator -->|"token validation"| Identity

  Orchestrator -->|"starts workflows (trigger table)"| Temporal
  Identity -->|"starts workflows (trigger table)"| Temporal
  Temporal -->|"assigns tasks"| Worker

  Worker -->|"client_credentials + REST"| Identity
  Worker -->|"client_credentials + GraphQL"| Orchestrator
```

The Worker's arrows are ordinary API calls, drawn like the Portal's, because the Worker is an ordinary
caller with bounded permissions. Services that start workflows — the Orchestrator and Identity — hold a
Temporal client and a trigger table, never a worker.

---

## Responsibility boundary

- Only the Orchestrator writes platform business state.
- Only Identity writes authentication state.
- The Portal and the MCP Server write neither. They are clients of both.
- Workers write nothing directly. The Platform Worker changes state through public APIs as an
  authenticated caller; tools it runs write to runtime surfaces, never to either service's store.
- **Business rules live in the Orchestrator.** Workflows sequence and carry; they do not decide what a
  value resolves to or whether an act is allowed. What the Worker needs decided, it reads from the
  Orchestrator already decided.
- Temporal carries starts, retries and history. Business rules never live there.

---

## Consequences

### Positive

- Later ADRs can name a component without re-explaining it.
- No service has to guess whether it may write a piece of state.
- Components scale and deploy independently, and the Worker's queues can be split across fleets.

### Negative

- More services to operate than a single deployable.
- Cross-component calls are network calls, with the latency and failure modes that implies.
- The "business rules live in the Orchestrator" line is a review discipline, not a compile-time one: the
  Worker can reimplement a rule over data it has read, and nothing stops it.

---

← [ADR001: Architecture Decision Record (ADR) log](./adr001-add-adr-log.md) · [Index](./README.md) · [ADR003: Domain Modeling](./adr003-domain-modeling.md) →
