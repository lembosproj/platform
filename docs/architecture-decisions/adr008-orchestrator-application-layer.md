---
id: adr-008
title: "ADR008: Orchestrator Application Layer"
# prettier-ignore
description: Architecture Decision Record (ADR) for how intent reaches the Orchestrator's domain model — the contracts, mediator, pipeline, and read/write split of the Application and Infrastructure layers.
---

## Context

The domain model is settled: aggregates and invariants in [ADR003](./adr003-domain-modeling.md),
versioned building blocks in [ADR004](./adr004-versioned-building-blocks.md), authorization in
[ADR006](./adr006-three-layer-authorization.md), placement and delivery in
[ADR005](./adr005-delivery-model.md). What is left is how a request gets
from a caller to an aggregate method, and what happens on the way.

The Orchestrator is the only writer of platform business state
([ADR002](./adr002-system-design.md)), so every mutation passes the same gates. Doing that per
endpoint makes each new endpoint a chance to forget one, and the two most damaging omissions — a
permission and a unit of work — are both invisible at runtime.

Execution is durable and at-least-once ([ADR007](./adr007-execution-and-synchronization.md)).
Temporal activities call into this layer, and an activity that already committed can be redelivered.

There are several callers: a Portal, a future CLI, an SDK, and the platform Worker. They want the
same operations, and none of them should be where a rule lives.

## Decision

A CQRS Application layer sits between callers and the domain, mediated in-process, with one contracts
assembly that doubles as the wire shape.

### Three assemblies

| Assembly         | Holds                                                                                                       | References                         |
|------------------|-------------------------------------------------------------------------------------------------------------|------------------------------------|
| `Application`    | commands, queries, read models, handlers, read-store ports, pipeline behaviors, validators, request mapping | Domain, Core, trigger abstractions |
| `Infrastructure` | DbContext, EF configurations, repositories, read stores, response mapping, seeding                          | Application                        |
| host             | transport, DI composition, DbContext registration                                                           | Infrastructure                     |

`Application` references nothing that knows about a database, a transport or Temporal. The trigger
contract it writes to (`WorkflowTrigger`, `ILocalTriggerHandler`) is a plain shape, not a client.

**A request lives in the same file as the handler that executes it.** The two are read together and
change together. What a consumer builds against is the exported GraphQL schema — a file, not an
assembly — so no .NET separation is doing that job.

What the layer returns are **read models**, named for it: `ApiModel`, not `ApiResponse`, because
`Response` names a transport above this layer.

### A contract declares one interface, and it is ours

A request names `ICommand<TSelf>` or `IQuery<TSelf, TResponse>` from `Application.Common`, never the
mediator's own interface:

```csharp
public sealed record RenameApiCommand(Guid Id, string Name) : ICommand<RenameApiCommand>;
public sealed record GetApiByIdQuery(Guid Id) : IQuery<GetApiByIdQuery, ApiModel?>;
```

These are aliases, not a layer. Each inherits the mediator's `IRequest<,>` and the plain
`ICommand`/`IQuery` marker. `ICommand<TSelf>` is a one-argument shorthand because almost every command
returns the affected aggregate's id. The plain markers are what the pipeline *tests* (`request is ICommand` runs on
every request), while the generic pair is what a contract *declares*, so a single type check stays on the request path.
The mediator package reference is confined to `RequestMarkers.cs`.

### What a host must supply

Beyond calling the two `Add*` extensions, a host provides three things:

|                         | Why the layer cannot register it                                                                               |
|-------------------------|----------------------------------------------------------------------------------------------------------------|
| `OrchestratorDbContext` | the host owns the connection string and the provider                                                           |
| `ICurrentPrincipal`     | read from a validated token, so only a transport can produce it                                                |
| `ILogger<T>`            | the host configures logging; calling `AddLogging()` here would override a host that configured it deliberately |

That list is enforced rather than documented. `OrchestratorServices` in the test project composes the
container the way a host does and asserts, with `ValidateOnBuild` and `ValidateScopes`, that every
registration can be constructed. A separate test pins the set of Application abstractions, so a new
one cannot appear without either a registration or a deliberate addition to the list.

Leaving the DbContext to the host is what lets repository tests point the same model at SQLite while
production points it at Postgres.

### A request is the contract

One type is both the payload and the mediator request. There is no parallel DTO hierarchy, because
two hierarchies expressing one operation is two places to change and one to forget.

Closed sets cross the wire as strings and are parsed in one place, `RequestMapping`, whose failures
name the field **and the accepted values**. A caller who sent `"buisness-area"` needs to know what was
expected. Validators check shape only — required, length, range — and do not re-list closed-set
members, which would leave two places to update when a set grows.

The values are named as the API names its enums, `OPEN_API` where the code says `OpenApi`, and both forms are
accepted in any case, so a client can send back a value it read. A list filter is parsed the same way
(`RequestMapping.ToFilter`) and refuses a value outside the set: a filter that skipped what it could not read returned
every row. Where a closed-set string is declared, a command's property or a filter's, it carries
`[AcceptedValues(typeof(TheSet))]`, and the schema says "One of: …" from it, so a client learns the values before a
refusal does. A query's argument in the GraphQL layer names the filter's property instead of the set, because that
layer may not name a Domain type. The attribute documents; the parse enforces. `SchemaSurfaceTests` finds every parse
in the source and fails when the field it reads lists no values, or lists the values of a set the code does not parse
it into.

### DispatchR in process; durability belongs to Temporal

The mediator is [DispatchR](https://github.com/hasanxdev/DispatchR): in-process, no broker, no
outbox. There are **no integration events**.

Anything that must survive a crash, a retry, or a second service is a Temporal workflow, and
Temporal's history is the durable record. A message bus alongside it would be a second durability
mechanism with a second failure mode, and the two would eventually disagree.

### An event that implies work is mapped by a function, never a handler

Some domain events oblige work across a service boundary: an assigned role has to reach Identity's
claims, an archived user has to lock an account. ADR007 makes that a Workflow reached through a
durable trigger row, written by the same `SaveChangesAsync` that turns each event into its audit
entry.

What produces it is a pure function over the closed set of events, `WorkflowTriggerMap.For` — one
file, one `switch`, returning a trigger or nothing.

It is deliberately not a domain event handler. A handler is a place where arbitrary code runs on an
event, and the first one to call a second aggregate, send a mail, or await an HTTP client turns this
mediator into an integration bus nobody decided to adopt. A function whose only return type is a
trigger row cannot grow into one.

The map is **mode-blind**: it does not read `UserManagement:Mode`. What a Workflow may write in
directory-sourced mode is the Workflow's business, and reading the mode here would put it in two
places that could disagree.

### The pipeline order is declared

```text
DomainRejection → Telemetry → Validation → Permission → UserManagementMode → UnitOfWork → ExpectedConcurrencyToken → handler
```

Each position is chosen so the cheapest refusal happens first:

- **DomainRejection** is outermost, so a domain rejection leaves the layer as the Application's own exception
  ([ADR009](./adr009-api-surface-and-service-defaults.md)), while every behavior inside it still sees the domain's.
- **Telemetry** is next, because the outcome most worth recording is a refusal, and a refused
  request raises no domain event and opens no unit of work.
- **Validation** is next, so malformed input costs no database read.
- **Permission** is next, so an unauthorized caller never reaches a handler. It reads
  `[RequiresPermission]` once per closed generic into a static, so reflection is paid at first use.
- **UserManagementMode** refuses writes the directory owns in directory-sourced mode
  ([ADR010](./adr010-directory-sourced-onboarding.md)). After permission, so a caller who lacks the
  permission is told that rather than told how this deployment sources its users.
- **UnitOfWork** wraps only allowed work. It commits for `ICommand` only, so a read path can never
  write.
- **ExpectedConcurrencyToken** is innermost, inside the unit of work, so an edit it refuses commits nothing (see
  below).

Policy is not a step of the pipeline. Work at an instance asks it at the request, at its gate and at its policy
steps ([ADR006](./adr006-three-layer-authorization.md)), however the work was asked for: from a field, by a trigger or
by a release that never passes through the pipeline.

The order is stated explicitly through the mediator's `PipelineOrder` rather than inferred from
registration sequence, which does not determine chain order. Each adjacent pair is pinned by a test
whose two possible failures are distinguishable: a malformed and unauthorized request must fail on
validation, and an unauthorized one must be refused before its handler runs.

Every request is marked `ICommand` or `IQuery`, inherited from what it declares, so the marking
cannot be forgotten separately. A request that is neither would skip the commit decision — failing to
commit, or committing on a read path — and both are silent, so a test refuses to let one exist.

### Telemetry records the request, never the request body

The outermost behavior opens one span per request on an `ActivitySource` named for the assembly, so a
host subscribes once. It records the request's type name, the acting principal, and a classified
outcome: `succeeded`, `refused`, `unauthenticated`, `invalid`, `not-found`, `stale`, `rejected`,
`cancelled`, `faulted`. A refusal and a fault are separated because one is a governance signal and the other
operational.

It records **nothing from the payload, and not even exception messages.** Commands carry names, email
addresses, vault paths, and raw configuration values, and domain and validation messages quote the
values that failed. A test asserts that a command carrying a name and an email leaves neither
anywhere in the span.

A span rather than log lines, because a trace started here joins the transport above and the database
and workflow calls below. A behavior rather than transport middleware, because HTTP is not the only
caller — Temporal activities and the platform Worker call this layer directly.

### Ownership reach is not a behavior

The second authorization layer is called by handlers after the aggregate is loaded, not by a
behavior. A behavior would have to re-load the entity to find its owner, doubling every mutation's
reads to answer a question the handler can answer for free.

Reach is therefore checked at the point a decision is made, not on every transition after it.
Recording an observation and completing a teardown skip it: reality does not need
permission to be recorded, and a report waiting for a principal with reach would leave the platform
blind.

Where an aggregate has no owner of its own — a `Workflow` is a record of an act, not a thing a group
possesses — reach is checked against the subject being acted on: the `Component`, the `Resource`, or
the `Environment`.

### Writes go through repositories, reads through read stores

A command loads an aggregate root through `IRepository<T>`, calls a domain method, and persists
through the unit of work. A query never touches a repository. It reads through one of two ports, and
which one depends on what it needs:

- **A read store**, in `Application`, returning contract types directly. This is what a query that shows
  something uses.
- **An aggregate reader** (`IEnvironmentReader`, `IWorkflowReader`, …), in `Domain`, returning the aggregate.
  This is what a query that has to *ask* the aggregate uses — placement, walks, drain plans, impact
  analysis — because the rule it needs is the aggregate's own (see below). A reader has every `Get…` of
  its repository and no `Add`, `Update` or `Remove`; the repository extends it, and both resolve to the
  same scoped instance, so a command that reads through one and writes through the other shares one
  change tracker.

A test follows every query handler through the services it is given and fails if any of them reaches a
repository or the unit of work.

Both are interfaces in `Application` and `internal` classes in `Infrastructure`, so callers depend on
the port.

Mapping is split by direction, enforced by assembly boundaries:

- **Request → domain** lives in `Application`, because it needs domain types and closed sets.
- **Domain → response** lives in `Infrastructure`, the only layer referencing both the domain and the
  contracts.

Where a stored value is a converted JSON column, the read store materializes and maps in memory
rather than projecting in SQL, which would give up the converters that re-assert a value object's
invariants on the way back.

**A rule with a single definition is never reimplemented as a SQL predicate.** Drift is
`WorkloadInstance.HasDrifted`; whether an instance runs what it is asked to is `WorkloadInstance.IsOutOfDate`. Queries
narrow in SQL and then ask the aggregate. A SQL version would be a second definition that could
disagree, and two internally consistent answers to one question is worse than one wrong answer.

### Idempotence is a property of the commands

Because activities are redelivered, every command an activity invokes returns without touching the
aggregate when it is already in exactly the state being asked for. Exactly that state and no wider:
naming a step that was never planned still fails, because absorbing it would report success for work
that never ran.

Where a command advances a counter rather than setting a status, that comparison does not apply and
the command takes the value it expects to be advancing from — compare-and-set.

**The concurrency token is not an idempotency key.** `AuditableEntity.ConcurrencyToken` answers *has
this aggregate changed since I read it*, and it is carried on every response's audit stamp so a
caller can send it back as the version it read (see below). It cannot answer *have I already applied this request*: it
counts every mutation, so it cannot tell a change made by this caller from one made by anyone else,
and a retry carrying a stale token would be refused as a conflict when the right answer was "already
done". A conflict looks retryable, so the retry loop never ends.

If per-request deduplication is ever needed beyond state comparison, the key is a caller-supplied
request identity — the shape `Instance.RecordDeployment` already has, where the group execution that made a
deployment is recorded with it, so the same apply recorded again changes nothing — not a version number.

### An edit can name the concurrency token it was read at

The concurrency token alone refuses a stale save only when two writes race inside one handler's
load-to-save window. A person who opened a sheet before a colleague's save, and saved after it, wrote
over that save without either of them being told. So an edit of an aggregate a caller has read takes
an optional `expectedConcurrencyToken` — the `audit.concurrencyToken` it read — and is refused with
`PRECONDITION_FAILED`, *"Changed since you read it; re-read and try again"*, when that is no longer
the aggregate's token. It is named for the token rather than called a version: a version is what a building
block publishes ([ADR004](./adr004-versioned-building-blocks.md)), and one word has one meaning.

It is declared, not written per handler. A command implements `IExpectsConcurrencyToken` (`Id`,
`ExpectedConcurrencyToken`); `ExpectedConcurrencyTokenBehavior` holds the expectation for the handler's
duration; and the comparison is made **where the aggregate is loaded**, by the DbContext's change tracker,
against the token as loaded. One comparison closes both windows: nothing between the caller's read and the
handler's load is missed, and from the load to the commit the token's own check already applies. A
behavior that re-read the token beside the handler's load would leave a save landing between the
two unseen. An aggregate already loaded when the expectation is set is compared at once.

- **Optional.** No token, no check. An activity never sends one: its retries are made idempotent by state
  comparison (above), and a token would turn a redelivery into a refusal.
- **The root's token, including for a draft.** A draft is inside its root and every draft edit
  moves the root's token, so `Id` on a draft edit is the root's and the token is the one a caller
  read off it.
- **Which commands.** Edits made against something a caller has on screen. Creating, publishing, discarding and
  lifecycle acts are not marked; they are judged by the domain's own state rules
  ([code conventions](../code-conventions.md#an-edit-says-which-concurrency-token-it-was-made-against)).
- **A marked command whose handler never loads its aggregate fails** rather than reporting a check it
  did not make.
- The refusal is an Application exception, `StaleConcurrencyTokenException`, mapped by the schema's error
  filter to the code the host gives a lost race — both mean the same thing to a caller.

### Every request declares a permission, and the build proves it

`PermissionRegistry` is validated at startup and asserted by a test. A request with no
`[RequiresPermission]`, or one naming a permission outside the closed set, fails the build rather
than the deployment. Both failures are invisible at runtime: an ungated command is reachable by any
authenticated caller, and a misspelled permission gates nothing while looking configured.

## Consequences

### Positive

- One place per cross-cutting concern. Adding an operation cannot forget validation, a permission, or
  a transaction.
- The exported schema is publishable as-is, so Portal, CLI, and SDK share one definition of every
  operation, carrying no .NET dependency.
- Handlers stay readable: load, call the domain, save. What is left in one is the cross-aggregate
  check that has nowhere else to live.
- Read models are shaped for their callers without pressuring write-model invariants.
- Retried activities are ordinary rather than exceptional.
- Every refusal is a classified span, so an operator sees probing and faults apart, and no span carries what a
  request sent.
- The host contract is a test rather than a paragraph, so it cannot silently grow.
- A caller that sends the concurrency token it read cannot overwrite a change it never saw, and no handler had
  to learn how.

### Negative

- Everything on the wire being a primitive means invalid values fail in mapping rather than at the
  type system, so the quality of those messages matters.
- Request mapping and response mapping live in different assemblies. It is the right split and still
  two places to look when a field is added end to end.
- One type serving as both published shape and mediator request means a breaking schema change and a
  breaking internal change are the same edit. Renaming a command renames a schema input. The
  exported-schema gate makes that a visible diff, and a public SDK will eventually need versioned
  types regardless.
- The in-memory mediator gives no durability, so an operation that wants "just retry this part" has to become a
  workflow or become idempotent. The trigger row is not a middle ground: it carries nothing and retries nothing.
- A command that raises an event the map recognises starts work as a side effect of committing, and
  the handler says nothing about it. That is intended — the obligation belongs to the event, not to
  whichever command raised it — and it means reading a handler no longer tells you everything that
  will happen. The map is the second place to look, and deliberately the only one.
- State-comparison idempotence cannot tell "already applied by me" from "someone else put it in this
  state". Acceptable while every writer of an aggregate is one workflow, and worth revisiting if that
  stops being true.
- The expected-token check lives in the change tracker's load event, which a reader of a handler
  does not see. A handler loading its aggregate untracked would compare nothing; the behavior turns
  that into a fault rather than a silent pass, but only on a request that sends a token.
- Handler tests construct handlers directly and bypass the pipeline, so the behaviors are exercised
  only by the composition tests — a few tests carrying a large share of the wiring's coverage.

---

← [ADR007: Execution and Cross-Service Synchronization](./adr007-execution-and-synchronization.md) · [Index](./README.md) · [ADR009: API Surface and Service Defaults](./adr009-api-surface-and-service-defaults.md) →
