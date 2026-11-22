---
id: adr-007
title: "ADR007: Execution and Cross-Service Synchronization"
# prettier-ignore
description: Architecture Decision Record (ADR) for using Temporal as the durable execution and synchronization substrate across the Orchestrator, Identity, Portal, and execution workers.
---

## Context

Two problems need the same solution.

Work at instances — building infrastructure and rolling out software — is long-running, multi-step, and can fail
partway through. It needs retries, compensation, and a trustworthy history.

Platform state is split across two services ([ADR002](./adr002-system-design.md)). The Orchestrator
owns users, groups, roles, and permissions; Identity owns accounts, credentials, sessions, and
claims. The two stores have to stay consistent: someone who joins must exist in both under one
identifier, someone who leaves must lose access in both, and a role change must reach the claims
Identity issues.

One durable execution model should cover both.

---

## Decision

[Temporal](https://temporal.io) is the platform's durable execution engine for all cross-service
synchronization and all execution-plane work.

Every long-running or cross-service operation is a **Workflow**. Every unit of work that touches
something outside the Workflow is an **Activity**, executed by a **Worker**.

### Where workflows live

Workflow definitions live in the Platform Worker, because a definition is only reachable by the
Worker polling its task queue. A service may hold a Temporal client to start a Workflow, but does not
execute one.

Tool work follows **capability-scoped routing**: a tool step goes to the queue of the worker fleet that has the
binary it names and can obtain the credentials it needs, never to a fleet per cloud. The module fleet runs Terraform
and OpenTofu against every target type a module can work against, and the Helm fleet runs charts. So a new cloud is a
new target type and credential, not a new fleet. The fleets and their queues are
[ADR012](./adr012-workflows.md)'s.

### Payloads

Every client and worker in the platform turns workflow and activity values into payloads with one data converter,
`TemporalPayloads` in `Lembos.ServiceDefaults.Temporal`. It is Temporal's default JSON converter with one change:
**an enum is written as its member's name, not its number.**

A payload stays in workflow history for as long as the workflow runs, and a workflow can run across an upgrade. If
enums were numbers, renumbering one would make a running workflow read a different member from the one that was sent,
and nothing would report it. With names, an enum is like a property: its name is what crosses the wire. The converter
also refuses numbers on read, so a client that connects without it fails at once instead of being read as another
member.

This is fixed before the first release because changing the encoding later breaks every workflow in flight, just as
renumbering would. So every connection that sends or reads payloads uses this converter: the services' clients and
workers through `AddTemporalClient`, and the integration tests' own clients and workers.

A trigger row stores the workflow's argument the same way. `WorkflowTrigger.Create` takes the argument and
serializes it itself, enums by name, and the dispatcher reads it back with the same options, refusing numbers. A row
can still be pending while an upgrade is rolled out, so a number in it would start the workflow with the wrong
member just as a number in history would.

### Committing a decision and starting the work it implies

These are two writes to two systems and cannot be made atomic. Temporal is not enrolled in the
database transaction, so the order is fixed:

1. **Commit first.** The decision is durable before anything external hears about it. No network call
   happens inside the transaction, which would otherwise tie row locks and pool capacity to
   Temporal's availability.
2. **Start with a deterministic Workflow id** derived from what was committed. A retried start is
   rejected by Temporal as a duplicate instead of running the work twice.
3. **Make what was never started discoverable.** A process that died between commit and start leaves
   work owed, and something has to find it.

Most work has no status that says it is owed. A role assigned, a name changed, an account archived —
each leaves the aggregate describing what is true, not what is owed. Nothing distinguishes
"synchronized" from "not yet synchronized", because Identity having been told is not a fact about the
User. So the platform writes the owed work down, for every start: a step group reached, approved or
cancelled goes through the same row as a role change.

The reverse order — start, then commit — is worse. The commit can fail on its own, leaving a Workflow
running against an aggregate that does not exist. "Committed but not started" is recoverable because
it is discoverable. "Started but not committed" leaves nothing to find it by.

### Workflow triggers

Where the aggregate carries no status meaning work is owed, the same `SaveChanges` writes a
**trigger**: one row saying *start this Workflow, with this argument, on this queue*. A dispatcher in
the owning service claims it, starts the Workflow, and deletes it.

This is not a transactional outbox. An outbox is a durable record of what happened, published to
subscribers, that keeps existing alongside whatever consumed it — which is how two durable records
come to disagree. A trigger carries no business payload, nothing subscribes to it, and it is deleted
as soon as Temporal accepts the start. It exists only between commit and start. It is a durable
handoff, not a durable log.

Four properties make it work:

1. **The row is written by the same `SaveChanges` as the state change.** If the commit fails, nothing
   was triggered. If it succeeds, the trigger cannot be lost.
2. **The row's own id is the Workflow id.** Minted in that transaction, it is stable across retries,
   so a dispatcher that crashed after starting and before deleting retries with the same id and
   Temporal rejects it. At-least-once dispatch becomes exactly-once execution with no deduplication
   table.
3. **Claiming is a lease, not a held lock.** The dispatcher stamps a lease in one short transaction,
   starts the Workflow outside any transaction, and deletes the row in another.
4. **A row is never deleted because starting it failed.** Failure lets the lease expire, and that
   expiry is the retry.

**One trigger per aggregate is in flight at a time.** Each row names the aggregate it concerns and
the claim takes the oldest row per aggregate, so triggers for one User dispatch in written order
while different Users proceed in parallel.

That orders dispatch, not execution. A Workflow may still be running when the next trigger for the
same aggregate starts. Synchronization Workflows carry an aggregate id rather than a diff and push
whatever is currently true, so a later run reads later truth — but a run reads in one activity and
writes in another, and the earlier run can write last. So **every push says which concurrency token it read**:
the aggregate's, which grows with every change, and which Identity records on the
account it takes a push for (`SyncedConcurrencyToken`). A push older than that is overtaken and changes nothing;
an equal or newer one is applied, and a newer one is recorded even when it changes nothing else, or an
older push read between the two would still get through. The directory sync, which writes accounts
directly, records a departure in the Orchestrator first and archives the account at the token the
departure left. Two racing runs then land on the newer read's answer whichever writes last. A Workflow
that needs ordered execution asks for a per-aggregate Workflow id and signal-with-start.

**A sync confirms what Identity took.** A change to what a person may do — a role assigned or removed, an
archive or restore — and a change to what a role grants are recorded on the aggregate with the version they
were made at, and the person or role awaits Identity until a sync that read that version or a later one has
pushed it and said so: the person's after its roles, the role's after its definition, each through an internal
operation and only after the push was accepted. An older read cannot clear the wait, so of two racing runs only
the one that carried the change does. The confirmation is a change like any other — audited, announced, a new
version — so the Portal hears that a person's token can now be renewed (ADR006) and the person's page stops
saying the change is not yet in effect. It maps to no Workflow, or each confirmation would start the sync that
confirms it again. Seeded principals and built-in roles never await one, since no sync runs for them.

**Seeded principals are never synchronized.** The bootstrap administrator, the platform's own
principal, and the built-in service accounts exist on both sides already, seeded from one declaration
in `Lembos.Core` under reserved identifiers.

This is a guard, not tidiness. Synchronization makes Identity's role membership a mirror of the
Orchestrator's. The administrator principal is seeded here without roles while Identity seeds that
account with Administrator, which is what makes a fresh installation administrable. Mirroring would
strip the one account able to grant anything. The same applies to built-in roles: a sync may put
people into Administrator and may not re-scope it.

**What decides that an event implies work is a function, not a handler.** Its whole vocabulary is a
trigger row, which is what keeps this from becoming a message bus.

**A trigger that cannot start accumulates rather than failing loudly**, so the dispatcher is
instrumented: pending count, oldest pending age, starts, failures, and attempt distribution. The
platform ships the signal; the platform team builds the alert.

There is no supersede. A trigger made irrelevant by a later one is wasteful, not wrong, because the
Workflows converge on current state. The exception is an irreversible external effect — an invitation
email owed to somebody archived two seconds later — and the rule for it lives in the Workflow:
**re-read the aggregate immediately before any irreversible outward-facing effect, and skip it if the
world has moved on.**

### Identifier authority

**Whoever creates the principal mints its identifier; the other service adopts it.** A person's
account originates in Identity, so Identity mints the GUID and the Orchestrator stores its `User`
under the same one. A service account created by an administrator originates in the Orchestrator, so
the id flows the other way.

A token's `sub` is the identifier of the principal that authenticated, and `CreatedById` is a foreign
key. If both services minted their own identifiers for the same person, `sub` would name a row that
does not exist and every write by a signed-in caller would be rejected by the database.

It also makes synchronization idempotent by identifier rather than by email. Temporal delivers an
Activity at least once, so a redelivery has to recognise what it already created, and it can only do
that by an id that was knowable in advance. Email does not work for principals that have none.

### Some triggers are handled in the service that owns the table

A trigger type may be handled by an `ILocalTriggerHandler` in the owning service instead of starting a
workflow. The row keeps every guarantee above — committed with the event that owes it, claimed by one
dispatcher, retried with backoff until it succeeds, ordered within its partition — and only the last
step differs.

It is for one case: **this service deciding what comes next from state it already holds.** A
workflow there would be a round trip to a worker and back through this service's own API to send the
same command. Work that calls another system, or waits on the world, stays a workflow. Release progress
([ADR015](./adr015-releases.md)) is the case this exists for; making a connection check from its subject's ask, and
ending a check's attempt once its last group has ([ADR018](./adr018-connection-checks-and-source-access.md)), are
others.

The word **workflow** names two things that meet here. A domain workflow (`Workflow`, ADR012) is a record of the work:
its steps, attempts and what each step did. A Temporal workflow runs one attempt of it on a worker, named after the
domain workflow it runs, under an id made of the workflow and the attempt, so a redelivered start finds the one already
running. An instance step group's plan half, its apply half and a person's cancel are Temporal workflows of their own,
with ids made of the workflow, the attempt and the group. All three are partitioned by their workflow, so a cancel is
never sent ahead of the half it stops.

**A trigger may be due later than it is written**: a teardown's grace is passed at its end, and the owners of what
still stands in a drained slot are told at its deadline. Its row is not claimed before that time. A partition's rows
are claimed oldest first, so such a row has a partition of its own, named by what it is for and when it is due. In a
partition shared with other triggers it would hold every later one back until then: a cancelled teardown would not
end, and an environment would not release.

A local handler acts as the **platform principal** (`ActingAsPlatform`) with a permission set stated
beside it and no wider, so what a background decision may do is visible in one place.

### Portal

Portal hosts no Worker and never talks to Temporal. The Orchestrator exposes what a workflow is doing
through its own API and subscriptions ([ADR013](./adr013-observability.md)).

---

## Diagrams

### Onboarding

The Workflow owns both writes, so no local commit precedes it and no trigger row is needed. That is
specific to directory-sourced onboarding: work the platform *discovers* needs no handoff, while work
the platform *decides* is triggered as above. Identity is written first because it mints the
identifier the Orchestrator adopts.

```mermaid
sequenceDiagram
    participant WF as DirectorySyncWorkflow
    participant Sync as Platform Worker
    participant Identity as Identity Server
    participant Orchestrator as Orchestrator API

    WF->>Sync: Execute activity ProvisionMember
    Sync->>Identity: POST /admin/accounts (service-account token)
    Identity-->>Sync: Account id
    Sync->>Orchestrator: registerUser with that id (GraphQL)
    Orchestrator-->>Sync: User created
    WF-->>WF: Record what the run did
```

### Tool-routed work

An instance step group's halves are tool-neutral; only the activity that runs the tool is routed, to the queue of the
tool the group's blueprint version names ([ADR012](./adr012-workflows.md)).

```mermaid
sequenceDiagram
    participant Orchestrator
    participant WF as InstanceStepGroupPlanWorkflow (queue execution)
    participant TF as Module fleet (queue execution-modules)
    participant Helm as Helm fleet (queue execution-helm)

    Orchestrator->>WF: Start via trigger row (group reached)
    WF->>Orchestrator: Resolve the configuration (GraphQL)
    alt the group's tool is Terraform or OpenTofu
        WF->>TF: Plan activity
        TF-->>WF: What the plan found
    else the group's tool is Helm
        WF->>Helm: Render and diff activity
        Helm-->>WF: What differs
    end
    WF->>Orchestrator: Evaluate policy (GraphQL)
```

---

## Consequences

### Positive

- One durable execution model for both execution work and cross-service synchronization.
- Retry, timeout, and compensation policies per Workflow and per Activity, instead of hand-built
  status tracking.
- A queryable history of every execution, usable for the audit requirements in
  [ADR003](./adr003-domain-modeling.md).
- Execution capacity grows by adding a task queue and a Worker fleet, not by changing Workflow code, and a new cloud
  needs no fleet of its own.
- Each service still owns its own writes. A Worker changes another service's state only through that
  service's public API.
- Temporal is the only durable record of asynchronous work. No message bus and no outbox, so there is
  one place to look for what should happen next. The trigger table is not a second record: it holds
  no payload, nothing but its dispatcher reads it, and a row disappears once Temporal knows.
- Work that must start promptly does, without waiting for a reconciliation pass.
- Enums that cross Temporal can be renumbered without breaking workflows in flight or pending trigger rows.

### Negative

- Temporal is a new operational dependency with its own persistence store.
- Workflow code has determinism constraints — no direct I/O, no wall-clock time, no unguarded
  randomness — that the team has to enforce in review.
- Long-running Workflows need versioning discipline: a definition cannot change incompatibly while
  executions started under the old one are in flight.
- **Renaming an enum member that crosses Temporal breaks workflows in flight**, as renaming a property does. A
  workflow started before the rename, or a trigger row written before it, cannot read the old name, so a rename
  needs the same versioning care as any other change to a workflow's arguments.
- **Activities execute at least once.** An Activity whose write committed but whose result was lost
  will be redelivered, so every command those Activities call has to be safe to apply twice
  ([ADR008](./adr008-orchestrator-application-layer.md)).
- **A trigger that cannot start is quiet.** It retries at a capped interval indefinitely and nothing escalates on its
  own, and a dispatcher can be misconfigured into silence. Only the oldest-pending-age gauge makes either visible,
  and only if somebody alerts on it.
- **A trigger handled locally is a second way to dispatch.** A type that neither a handler takes nor a workflow
  serves is a start that fails and is retried until somebody notices.
- **Nothing supersedes a trigger.** Work made irrelevant between commit and dispatch still runs. That
  is affordable only because these Workflows converge on current state.

---

← [ADR006: Three-Layer Authorization](./adr006-three-layer-authorization.md) · [Index](./README.md) · [ADR008: Orchestrator Application Layer](./adr008-orchestrator-application-layer.md) →
