---
id: adr-009
title: "ADR009: API Surface and Service Defaults"
# prettier-ignore
description: Architecture Decision Record (ADR) for how the Orchestrator is exposed — one GraphQL schema over the Application layer, exported as the published artifact — and how cross-cutting host concerns, the services' TLS and health listeners among them, are packaged for reuse.
---

## Context

[ADR008](./adr008-orchestrator-application-layer.md) stops below the transport: hundreds of requests,
each a command or query that is also a mediator request, each declaring the permission it needs.
Something has to expose them.

The **callers are programs**, not people writing requests by hand. A Portal, a Worker, a CLI, and
eventually an SDK consume this surface and need a definition to generate against.

The **surface is large and grows with the model.** Anything requiring per-operation transport code is
a per-operation chance to omit one, and an omission is invisible: an unreachable command looks like a
command nobody has called.

The **entities reference each other constantly.** A component has an owner, a blueprint, a system,
and a parent. "Show me this component and who owns it" is the normal question, and a surface that
answers with an id makes every normal question two requests.

---

## Decision

### GraphQL schemas from one assembly, served by Hot Chocolate

The Orchestrator serves two schemas, both built from the one GraphQL assembly. There is no REST surface and
no OpenAPI document.

- **The public schema, at `/graphql`,** is the contract a person's tools, a team's pipeline and the community
  build against. It leaves out every field whose permission is internal (ADR006) and every subscription, so
  what the platform's own machines do — and changes whenever they change — never becomes a promise to anybody
  else.
- **The internal schema, at `/internal/graphql`,** is all of it: the public operations, the internal ones, and
  the subscriptions. The platform's own machines are served it — the Worker, and the Portal's watcher — on a
  listener of their own.

The two schemas are served on two listeners of the one process. The public listener is what an ingress publishes;
the **internal listener** is a second port (`Internal:Port`, which the app host declares and the platform contract
sends, 8431 locally) that no ingress or route publishes, behind a Service of its own that a network policy opens to
the Worker and the Portal alone. Each listener answers for its own schema only, and a 404 for the other's — told by
the port the connection arrived on (`InternalListener`), which the caller cannot write, as Identity's internal
listener is. Who may be served each schema is ADR006's: a declared machine's token the internal one alone, and
nobody else's. The Worker and the Portal's watcher reach it as a named endpoint, `https://_internal.orchestrator`. A
host composed without the contract — a test, the schema export — has one listener and serves both schemas on it,
saying so in a warning; the caller rule holds there all the same.

The permission decides which schema a field is in, as it already decides who may call it, so there is no
second list of what is internal: `[Operation<T>]` and `[FieldPermission]` mark a field whose permission is in the
`internal` scope, and `PublicSurface.Interceptor` drops the marked fields — and the subscriptions — from the
public schema, with what only they used (`RemoveUnreachableTypes`). The subscription classes extend
`Subscription` rather than declaring `[SubscriptionType]`, which would add the root to both schemas; the
internal one adds it, and the public one has none. Each subscription is a stream held open on a pod, which is
the Portal's to hold for its pages: what the community is pushed is the webhook catalog (ADR020).
`SchemaSurfaceTests` asserts the public schema has nothing internal and the internal one has everything the
public one has.

**A field shaped for one of the Portal's screens is tagged `portal`** (`[PortalOnly]`): counts for a tab, an editor's
vocabulary, a summary for the home page. It stays on the public schema, because the Portal reads it as the signed-in
person and the internal schema serves only the platform's machines. It is not part of the contract, and may change
or go in any release. A third schema, `contract`, is the public one without the tagged fields. It is never served:
it is built only when `schema export` asks for it (`LazyInitialization`), and it is what `contracts/` publishes.
Serving the Portal's fields from a schema of their own, so the public endpoint refuses them to anybody else, is
possible later without breaking the contract, because the tag already names them. `SchemaSurfaceTests` asserts the
contract leaves every tagged field out.

A caller that can traverse asks once for what it needs. A caller that cannot either round-trips per
reference or gets a response type shaped for one screen, which is what makes a surface grow two shapes
of every aggregate — a full one and a summary — because a list cannot afford the full one and nothing
else can trim it. Here there is one read model per aggregate, and its expensive parts resolve only
when selected.

One protocol, one error shape, one auth integration, one generated client.

### The schema cannot silently lose an operation

A hand-authored surface has nothing that makes a field appear when a command is added, and a missing
field is invisible. So it is asserted.

Every root field carries `[Operation<TRequest>]` naming the command or query it dispatches.
`SchemaSurfaceTests` asserts that every public `ICommand` and `IQuery` in the Application assembly is named
exactly once, that no `[Operation<T>]` names something that is not a request, and that nothing is
exposed twice.

Operations without a field yet are listed in `PendingOperations.txt`, checked in both directions: a
request neither exposed nor listed fails, and a listed request that *is* exposed fails as a stale
entry. Adding a request forces a choice — give it a field, or write down that you did not. A command only the
Orchestrator sends itself, from a local trigger handler ([ADR007](./adr007-execution-and-synchronization.md)), is
`internal` to `Application`: it is no contract, so it has no field. It still declares its permission, and the
startup check and the pipeline hold it to that as they hold every other request.

### Authorization is enforced in two places

**Root fields go through the mediator**, so `PermissionBehavior`, `ValidationBehavior`,
`UnitOfWorkBehavior`, and `TelemetryBehavior` run as ADR008 specifies. The
field's `@authorize` policy is read off the request's own `[RequiresPermission]` by a descriptor
attribute, so a permission is written once, next to its handler.

**Nested fields do not.** `api.owner` is resolved by a DataLoader straight over a read store: no
behavior runs. Every nested field states its own permission, and they are deliberately not all the
parent's — reading an Api does not entitle you to read the group that owns it. A caller holding
`catalog:apis:read` but not `organization:groups:read` gets the Api and an error on `owner`, which is
correct rather than a leak.

**An interface's worked-out field is resolved by each type.** A domain type per value is served as an interface with an
object type each ([ADR003](./adr003-domain-modeling.md)): `BlueprintVersion` has a type per blueprint type, with
`WorkloadBlueprintVersion` between, while `Blueprint`, whose types hold the same fields, is one type. A type that
inherits an interface's resolver does not inherit its `@authorize`, so it would serve the field to anyone. So a field
worked out per request — a blueprint version's `readiness`, a workload version's `runsOnBlueprints` — is declared on
the interface, so a reader asks for it of any version, with a resolver that refuses; every type resolves it with its
own permission.

`SchemaSurfaceTests` asserts that every resolver declares a permission, that every type resolves each field its
interface declares, and that every root field carries an authorize directive **in the built schema**. The last matters
separately: a directive configured but never applied looks identical in source and gates nothing.

### Mutations return a payload and take the command as input

`createApi(input: CreateApiInput!): ApiPayload!`. The mutation dispatches the command and re-reads through the same
query a caller would use, so what the payload holds is the read model:
`ApiPayload { api: Api, errors: [MutationError!]! }`. One payload serves every mutation that returns the same type,
rather than one per mutation. A mutation that returns only an id answers `IdPayload { id }`. Every payload implements
`interface Payload { errors }`, so one fragment reads the refusals of any of them.

**A payload only internal mutations return implements `InternalPayload` instead.** The public schema keeps every
type that implements an interface it reaches, however the type was found. An internal payload that implemented
`Payload` stayed in the public schema with no field to reach it, and brought the access and session types it holds
into the contract. `SchemaSurfaceTests` asserts every payload in the public schema is one a public mutation returns.

**The id it re-reads is the input's, not the command's return value.** Most commands return the
affected aggregate's id and the two match, but drafting commands — `StartApiSpecDraft`,
`StartBlueprintDraft`, `PublishEnvironmentVersion` — return the *child's*
id, which is the one thing the caller cannot derive. Re-reading that would answer null.

**The payload is there from the first release** because it cannot be added later without changing every mutation's
result, which is a new major version. Typed errors for one rule can be added later without breaking anyone: each is a
new member of the `MutationError` union.

**The payloads are written here, not made by Hot Chocolate's mutation conventions.** The conventions wrap a mutation's
arguments in a generated input type, and every resolver here already takes one input object, so applying them gave
`createApi(input: { input: { … } })`. Each payload is a record beside the mutations that return it, with `Of` and
`Refused`, and one helper, `MutationPayload.RunAsync`, turns a resolver's result or refusal into it.

**An abstract record between a union and its variants is an interface too.** It implements the union's interface, and
its variants' types implement both: `ModuleTool implements BlueprintTool`, so a client reads every module tool with one
fragment on `ModuleTool`.

**A value with one shape per type is written as `@oneOf`.** It is read as an interface with a type per case, and an
input cannot be an interface, so on the way in it is an object with one member per case, of which exactly one is set:
`expression: { template: "{{ component.name }}.example.com" }`, `reference: { environmentOutput: "tier" }`. The
member's name says the case, and its value holds what that case holds — the same parts the case's type is read with.
Nullable fields with "exactly one" left to the server would let a caller send two, and an editor read back which one
was meant. The directive is set in the GraphQL project, because the Application layer references no Hot Chocolate,
and the mapping there refuses any other count too, for a caller that is not GraphQL.

Every other value with a type each is written the same way: a credential is a member named for its type
(`credential: { awsRole: { roleArn } }`), a target's connection a member named for its target's type, an artifact's
source `git` or `oci`, a notification's address and a policy rule likewise. So a caller cannot send a field its type
does not have, such as a state bucket to a Kubernetes cluster. Read, every policy rule type also says the
`operator` it reads as, so a page words each rule alike.

### A rule with one definition is never reimplemented in a resolver

Several aggregates expose "which version is in force": `Blueprint.LatestRunnable`,
`Policy.EffectiveVersion`, `InstanceSpec.EffectiveVersion`, `Environment.EffectiveVersion`. Each is a
domain property, and the obvious resolver — pick the newest published version — is wrong for two of them:

```csharp
public PolicyVersion? EffectiveVersion => Status == PolicyStatus.Active ? LatestPublished : null;
```

That is null whenever the policy itself is not active. A resolver picking the newest published version
would report a suspended policy as enforcing. So the aggregate's answer travels on the version DTO as
a flag the read store sets while it still holds the aggregate, and the resolver picks the flagged one.
Both `versions` and `effectiveVersion` share one batched load.

### What a field costs is decided by where it lives

A read model carries what arrives with its own row: its columns and the converted JSON columns beside
them. Everything else — cross-aggregate references, child collections — is a field on the schema type,
resolved through a DataLoader batched across the page it appears on.

That is what lets one read model serve both `component(id:)` and `components`.
`components { nodes { name } }` is one query; adding `owner { name }` makes it two for twenty-five
rows, not twenty-six. A collection nobody selects costs nothing, which a stored column cannot do.

The line is where the data already is, not how it looks. `component.dependencies` stays on the read
model because it is a converted column that arrives with the entity.

### A request is priced, and a caller outside the platform has a window

A request is refused unexecuted when its field or type cost passes 5,000 (`OperationCost.Maximum`) or it
nests deeper than 16. Each root list declares `@listSize(assumedSize: 50)`, so a list is priced at a page
whatever `first` or `last` asks for: 5,000 buys about nine related fields on a page-sized list and refuses a list
inside a list. Depth bounds what cost cannot see — the catalogue's cycles, cheap per level and unbounded
in levels.

A price per request says nothing about a caller sending requests in a loop, so a caller has windows as
well: fixed ones, per principal, counted by each replica (`RateLimitConfig`). One window counts the summed field cost
of a caller's queries, and one counts their changes. The defaults are in
[Rate limits](../platform-configuration.md#rate-limits).

- **Charged once the operation is resolved**, by a request middleware, so the charge is the cost the
  analysis computed and the window is the operation's own. A request the cost limits refused spends
  nothing.
- **Field cost, with a floor.** Field cost prices resolvers, which is what reaches the database. A list
  whose rows resolve nothing further prices at almost nothing and still costs a round trip, so every query is charged
  a minimum.
- **Mutations by root field**, because one document can alias the same change as often as it likes. A
  document asking for more than a whole window is refused as too large rather than told to wait.
- **The platform is not limited.** The Portal acting for a person — a token issued to its client, which no
  browser is ever given — its watcher, and the declared service accounts
  (`BuiltInServiceAccounts.Declares`) are exempt: a window that refused them would be an outage the
  platform caused itself. Everything else is limited: a script or the CLI signed in as somebody, a pipeline on a team's
  service account, an integration somebody built. An operator exempts a client they have sized by its id in
  `RateLimit:ExemptClients`, read from the token's `client_id`.
- **A principal's window is its own** whichever client it calls through, and what the Portal's pages do for it
  spends none of it.
- **An AI agent has windows of its own, for each person it acts for.** The AI Agent Runner is a declared account, but the
  request is a person's tool and not the platform at work (ADR006). It is recognised by the client its delegated token
  names. Its queries have half a person's budget (`AgentQueryCost`), and its changes are counted apart too, so an agent
  that reads in a loop is stopped before it uses up what the person's own scripts need.
- **The Portal's API playground is the person's, not the Portal's.** A query typed there is sent through a client of
  its own that marks each request with the `Lembos-Api-Console` header, and the Orchestrator charges a marked request
  from the Portal's client to the person's windows, under the client id `portal-console`. Without the mark the
  playground would be an unlimited way to run any query from a browser tab. Only the Portal holds tokens issued to its
  client, so nobody else can send a request as it without the mark. The playground sends queries only: it refuses a
  mutation, a subscription or more than one operation before anything is sent. Pinned by `RateLimitTests` and
  `ApiConsoleTests`.

A refusal is the error `RATE_LIMITED`, written for a caller and saying when to retry, with `retryAfter` in
seconds as an extension. Over `application/graphql-response+json` and Server-Sent Events it is also a `429`
with `Retry-After` (`OrchestratorResponseFormatter`): a refused subscription answered `200` reads to a
client as the stream opening. A caller asking for `application/json` gets `200`, because such a client
stops at any other status before it reads the body.

**Unauthenticated requests are limited per address, ahead of authentication.** Identity leaves
introspection unmetered because this API is its only caller, so a loop of invented tokens here would be a
load test of Identity. A request answered `401` spends its address's window, and an address that has spent it is
refused before its next token is introspected. A `500` spends nothing: an Identity outage is nobody's guess, and
counting it would leave every Portal pod, one address for everybody on it, refused for a window after the outage
ended.

Rejected: a shared counter in Redis, which puts a round trip on every request to make exact a bound that
only has to be a bound; and windows per address for authenticated callers, which would make everybody on a
Portal pod one caller. Pinned by `RateLimitTests`, in the API tests and in the integration suite.

### A refusal the caller acts on is in the payload; one about the request is a GraphQL error

A mutation's payload carries the refusals a caller acts on, as members of `union MutationError`, each implementing
`interface Error { message }`:

| Exception                        | In the payload       | Why                                                                                     |
|----------------------------------|----------------------|-----------------------------------------------------------------------------------------|
| `ValidationException`            | `ValidationError`    | malformed input; `fieldErrors` names each field and why                                 |
| `NotFoundException`              | `NotFoundError`      | the entity does not exist                                                               |
| `RuleViolationException`         | `RuleViolationError` | well-formed, and the model refuses it in the current state                              |
| `DbUpdateConcurrencyException`   | `ConcurrencyError`   | someone else changed it first                                                           |
| `StaleConcurrencyTokenException` | `ConcurrencyError`   | changed since the caller read it ([ADR008](./adr008-orchestrator-application-layer.md)) |

A refusal about the request itself, and every refusal of a query, is a GraphQL error with a code in its extensions:

| Exception                        | Code                  | Why                                                                                     |
|----------------------------------|-----------------------|-----------------------------------------------------------------------------------------|
| `ValidationException`            | `VALIDATION`          | a query's malformed input, with per-field errors as an extension                        |
| `UnauthenticatedException`       | `UNAUTHENTICATED`     | no principal                                                                            |
| `ForbiddenException`             | `FORBIDDEN`           | one of the three authorization layers refused                                           |
| `NotFoundException`              | `NOT_FOUND`           | a query's entity does not exist                                                         |
| `RuleViolationException`         | `CONFLICT`            | a query the model refuses                                                               |
| `RateLimitedException`           | `RATE_LIMITED`        | a window is spent; the same request succeeds later                                      |

The Portal and the Worker read a payload's refusal under the code the same exception has as a GraphQL error
(`ValidationError` as `VALIDATION`, `ConcurrencyError` as `PRECONDITION_FAILED`), so a form or a retry decides the same
way wherever the refusal came from. The server side is pinned by `MutationPayloadTests`, and the Portal's reading by
`MutationOutcomeTests`.

Every exception the schema maps is the Application's own. A domain rejection
(`OrchestratorDomainException`) is translated to `RuleViolationException` at the Application's edge, so the
schema never names a domain type; the concurrency failure is the host's, added through `HostErrorMappings`.

`RuleViolationError` and `ConcurrencyError` matter most. A domain rejection is not a validation failure: the request was well-formed
and retrying it unchanged will be refused again. A concurrency failure **is** worth retrying once the
caller has re-read, so it must not share a code with the rejection. A caller that cannot tell them
apart either gives up on a retryable failure or retries a permanent one forever.

All three authorization layers answer alike. A caller cannot act differently on which one refused, and
naming the layer describes the shape of the guardrails to whoever is probing them.

Unrecognised exceptions are not mapped. They log with the exception and answer generically; the
message never reaches the response, because an unexpected exception's message can contain anything.

The concurrency case is supplied by the host rather than matched in the schema layer, which has no
business referencing a persistence library.

### Lists page by cursor

Every list is a connection: `apis(first, after, last, before)` returns `edges`, `nodes`, `pageInfo` and
`totalCount`. There is no offset paging: a `skip` counts rows, so a row added before it shows the next page a row it
already showed, and a cursor minted over an offset would look stable across inserts and not be. A list's read store reads a keyset page through GreenDonut's `ToPageAsync`. The page is ordered
by the list's sort key and then by the id, and a cursor holds the keys of its row. A row added before the cursor
therefore neither repeats a row on the next page nor pushes one off it, which a `skip` does. The order ends on the id
because the database may put two rows that tie in either order, and a cursor on one of them would then skip the other
or show it twice.

**The Application layer owns the page.** A list is a query such as `ListApisQuery`, which holds its filters as a
record of their own (`ListApisFilter`) and the caller's `PagingArguments`. Its result is GreenDonut's `Page<T>`, and the
read store ports take the filter and the `PagingArguments`. Both types are in `GreenDonut.Data.Primitives`, which knows neither a database nor Hot
Chocolate, so the layering rules allow it. A store reads a page of entities and maps it to a page of models with
`KeysetPages.MapItems`, and each model keeps the cursor of the entity it came from.

**Some lists are filtered in memory**, because the filter is a rule only the aggregate can answer: credentials (what a
credential allows and opens), a build's deploys (which attempt is a workflow's latest) and an Activity search (a title
is worked out as a row is read). These page by key in memory with `KeysetPages.ToKeysetPage`, so their cursors hold in
the same way. The workload instance list orders by references, which are stored as one converted column each and have
no cursor form. It reads the keys alone, pages them in memory, and then reads the page's rows. A filter that is applied
to a page after it is read (drift, a target's capability, a policy's phase) can leave a page shorter than asked.

**A page holds at most 50 rows**, and 25 when the caller names no size. A larger `first` or `last` is refused, and the
cost analysis prices every list at 50. What an entity holds few of is a plain list on the entity, such as its versions or
the places it stands ([ADR005](./adr005-delivery-model.md)).

**Relative cursors are on.** `pageInfo.forwardCursors` and `backwardCursors` give the pages near the one read, up to
five each way, each with its number. A forward cursor is read with `first` and `after`, a backward one with `last` and
`before`. This lets a client keep a numbered pager without an offset
([ADR017](./adr017-portal-page-conventions.md)).

**A work list the platform's own machines sweep takes a size, not a page.** `quietGroupExecutions`, `driftChecksDue`
and the retention reads on the internal schema answer the first `take` rows due. A sweeper acts on them and asks
again, so the rows it acted on are gone from the next answer, and a cursor would add nothing.

### The exported schemas are the published artifacts

The two served schemas are committed where the platform's own client is generated from them, in
`Lembos.Orchestrator.GraphQL.Client`: `Public/schema.graphql` and `Internal/schema.graphql`. The contract schema is
exported to `contracts/orchestrator.schema.graphql`, which is what consumers generate their clients from. The internal
one promises nothing to anybody outside the platform, so it is not published. All three are produced by
`schema export` from the same composition that serves traffic, so none can describe something the service does not do.

**The descriptions are the code's doc comments.** A `<summary>` and a `<param>` on a resolver, a command, a model or an
enum become the description of the field, input, type or value they describe; a `<remarks>` does not, so the reasoning
for a reader of the code stays out of the schema. The Application, Domain and Core projects write their XML
documentation files, and `OrchestratorNaming` reads them through Hot Chocolate's XML documentation provider. A
description is written for a client: no handler, aggregate or C# type name, and an ADR citation such as "(ADR013)" is
taken out as the schema is built (`SchemaDescriptions`). `SchemaSurfaceTests` pins both: a type from the Application
layer carries its description, and the contract cites no ADR.

**The Portal reads the contract it ships with.** Its Platform API page, with tabs for getting started, the reference
and a playground, uses the copy of `orchestrator.schema.graphql` embedded in the Portal at build time, not an introspection of the
running API: it is what a client may build on, it needs no token, and a release ships both together. The reference
groups the types by module. The tags are on root fields only, so each type is placed in the module whose operations
reach it in the fewest steps, and a type that several reach as closely is shared. The playground's editor completes
and checks a query against the same copy, which the Portal serves at `/reference/api/schema.graphql` with its digest
in the address. Its examples are the queries the Portal itself runs, embedded from the client's `Public/Operations`,
each with the fragments it uses, so an example is a query the client's build has already checked against the contract.

**The playground's tabs are kept in the browser, its answers are not.** Each person's open queries and variables are
in the browser's storage under their own subject, so a half-written query survives a reload. An answer is the
platform's data, and the browser's storage is readable by whoever uses the browser next, so answers stay in the
circuit's memory only (pinned by `ApiConsoleTests`). Signing out forgets the tabs too: every key a page keeps for a
person starts with `PersonStorage.Prefix`, and the shared sign-out form removes those keys as it submits, so the next
person on a shared machine finds none of them. A session ended elsewhere leaves them until the next sign-out in that
browser. A mutation, which the playground refuses, can be copied as a cURL command from the playground or from the
reference, to run with a token of the person's own. The page shows where a person's own tools reach the API, from
the Portal's `PlatformServices:OrchestratorPublic`, which the app host and the chart set to the Orchestrator's public
origin. Where `PlatformServices:McpPublic` names an MCP server, it also shows the settings to copy into an AI tool.

### AI tools read through an MCP server generated from the public schema

A person's AI tool connects to the platform over MCP, at `/mcp` on a host of its own. The tools are the public schema's
queries, generated when the server starts from the copy of the contract it ships with, so a new query becomes a tool
without code written for it. Only a short introduction to the tools is written by hand:

- **Only queries become tools.** A mutation does not, and the account the server acts through could not run one (ADR006).
- **Names, descriptions and accepted values are the schema's.** A query without a description gets a plain one made from
  its name. A closed set is listed to the agent before it tries a value.
- **A tool is offered only if the person may call it.** The schema names the permission of each query, and the token
  the server acts with carries the permissions. A field the person may not read is left out of the query.
  The list is marked as this person's alone and kept for a minute. A change to what they may do reaches it with the next
  token, within five minutes, and reaches a call as soon as it reaches any other.
- **An answer is small enough for a model to read.** One item comes with its own fields, and what it relates to as an
  id and a name. A list comes as short rows, 25 unless asked and 50 at most, with the total and the cursor for more. A
  long text is cut, and the answer says how many characters were left out.
- **A refusal is an answer.** It carries the field and the server's message, so an agent corrects the call. A spent
  limit says when to ask again.

Every generated query is checked and priced against the real schema by `ReadToolQueryTests`, so one the API would refuse
as too costly fails the build and not the person asking.

**The server is a service of its own,** in `Lembos.Mcp.Server`, and the tools are a library, `Lembos.Mcp.Tools`. It holds
no data: it calls the public API as any client does, so every rule and limit is the Orchestrator's. Each request stands
alone, so any replica answers it. It refuses a request that another site's page sent, and a token given anywhere but in
the header.

Rejected:

- **Serving MCP from the Orchestrator.** One service fewer, but the process that holds the platform's state would also
  hold a surface made for programs outside the platform, and a key to act for people. A tool's token would be one the
  Orchestrator accepts. The MCP specification and its SDK also change faster than the API, and the SDK needs newer
  packages than the rest of the platform uses.
- **Tools written by hand for chosen tasks.** They drift from the schema, and every new operation waits for one.
- **The CLI as an MCP server on the person's machine.** The agent's calls would be the person's own, so the audit log
  could not tell them apart. Each person would install it, and a tool that runs in a browser could not use it. The tools
  are in a library so that a CLI can still serve them to a tool that has no sign-in.
- **No MCP, with agents sending GraphQL.** It works, and nothing stops it. But each person would hand their agent a token
  that is good for everything they may do.

### What the contract promises

Within a major version, nothing in `contracts/orchestrator.schema.graphql` is removed or changed so that a client
built against it stops working. A field or an argument that is to go is marked `@deprecated`, with the reason and
what replaces it, and is removed only in the next major version.

A client must accept these, because a minor release may bring them:

- **A new value in an enum the API returns.** A client that fails on a value it does not know breaks on the next
  release that adds one.
- **A new member of a union, or a new type of an interface**, the `MutationError` union above all: a typed error for
  one rule joins it when a client needs to tell that rule apart.
- **New fields, types, and optional arguments and input fields.**

Fields tagged `portal`, and the internal schema, are not part of the contract and carry no promise.

Files rather than an assembly, which lets the Portal and the Worker reference no server project. Their
operations are `.graphql` documents checked against a schema at build time, so a document asking for
a missing field fails the consumer's build rather than its first request. One client project generates two
clients, each from a folder of its own holding its schema, its configuration and its documents:
`OrchestratorClient` (`Public/`), which the Portal's pages and a team's pipeline program call, and
`OrchestratorInternalClient` (`Internal/`), generated `internal` and visible to the Worker and the Portal alone, which
calls it as its watcher (ADR013) — so nothing that references the package for the public client can call an operation
only the platform's machines may. The schemas
live inside the project because the generator rebuilds a client only when a file of the project changes; read from
`contracts/`, a re-exported schema left the client generated from the old one.

`pr-validation` re-exports and fails on a dirty tree, which makes a schema change a reviewable diff
rather than something a rename does silently.

### Closed sets leave as enums and arrive as strings

A status, a lifecycle or any other field whose values are a closed set the domain owns is a GraphQL **enum** on the
way out. StrawberryShake generates a C# enum from it, so a renamed or added value is a build error in every consumer
that handles it, rather than a word one page silently fails to colour.

The enums are the domain's own, defined once in `Lembos.Core` under the module they belong to
(`Lembos.Core.Automation.AttemptStatus`) and used by the domain, the read models and the schema alike. A contract copy
in the application layer would be a second list kept in step with the first by a test. Values are `SCREAMING_CASE` on
the wire (`SUCCEEDED`), the GraphQL convention, and generated C# restores the PascalCase name. Where an enum's
name is already a type in the schema, `OrchestratorNaming` renames it.

The Portal keeps only presentation, as one exhaustive `switch` per enum, which the compiler checks
([ADR017](./adr017-portal-page-conventions.md)). The list a filter or a form field offers comes from `Enum.GetNames`,
so its words match what the server parses. The Portal suppresses CS8524, a switch missing an *unnamed* value such as
`(AttemptStatus)42`, because the generated parser refuses unknown words; a discard arm would also silence CS8509, the
error a new named value is meant to raise.

**On the way in, closed sets are strings**, parsed in `RequestMapping` with an error naming the accepted values
([ADR008](./adr008-orchestrator-application-layer.md)). An enum input would reject a bad value before the handler,
with a message that names neither the field's purpose nor the alternatives. A record that is both an input and an
output (a release graph's nodes and edges, a placement rule's selectors, a slot's declaration) therefore keeps string
fields in both directions until it is split into two shapes.

Three sets of fields stay strings because they are not one closed set: an entity-type name (`subjectType` on a
workload instance, `targetType` on a reference, `EntityActivity.type`), a field whose set belongs to another contract
(`EntityActivity.change`, the Portal's and the Orchestrator's shared vocabulary in `Lembos.Core`), and free text
(`EntityLink.type`). The catalogue's lifecycle and an environment's stage are closed, but they are value objects with
aliases and an ordering, so they are strings too.

### Authorization is unconditional; authentication is not

Authorization services are registered whether or not an Identity section is configured, because **the
schema depends on them**. Every field declares a permission policy, so a missing provider makes the
schema fail to build rather than fail open.

Only token validation is conditional. Without an Identity section the API starts behind a scheme that
authenticates nobody, so every request answers 401 until Identity is deployed. That is not the same as
running without authentication: an API with a mode where the token check is skipped has a mode where
every guardrail above it is skipped too.

Tokens are validated by **introspection**, so a revoked token stops working when Identity says so rather
than when it expires. What that costs is a round trip per request, and the API bounds it rather than giving
it up: an introspected principal is reused for `Identity:IntrospectionCacheLifetime` — thirty seconds by
default, never past the token's own expiry — before Identity is asked again. A revocation therefore takes
effect within that window. Zero switches the reuse off.

**Identity is asked inside the deployment where there is a way to.** `Identity:Url` is the issuer, the public
origin every token names, and the API checks each token against it. `Identity:InternalUrl`, where set, is where
the API fetches Identity's discovery document from, such as its Kubernetes Service. Identity builds the
document's endpoints from the address it was asked at, so introspection then goes there too. Through the public
origin, every request would depend on the load balancer and the ingress controller: when either fails, the API
serves nothing, although Identity is running. The calls also have a ten-second timeout. With `HttpClient`'s
default of a hundred seconds, one hung discovery fetch held every request behind it for that long.

### Service defaults are split by dependency weight

| Project                                | Holds                                                                                                                     | Taken by                               |
|----------------------------------------|---------------------------------------------------------------------------------------------------------------------------|----------------------------------------|
| `Lembos.ServiceDefaults`               | OpenTelemetry, health checks, service discovery, HTTP resilience, forwarded headers, CORS, security headers, listener TLS | every service                          |
| `Lembos.ServiceDefaults.Api`           | ProblemDetails mapping, resource-server authentication, permission policies                                               | services with an API                   |
| `Lembos.ServiceDefaults.Data`          | migrate-at-startup and seeding                                                                                            | services owning a relational store     |
| `Lembos.ServiceDefaults.Temporal`      | Temporal client and worker wiring, with tracing, the SDK's metrics and the credential the frontend checks                 | services starting or running workflows |
| `Lembos.WorkflowTriggers`              | the trigger table, its writer and dispatcher ([ADR007](./adr007-execution-and-synchronization.md))                        | services that start workflows          |
| `Lembos.WorkflowTriggers.Abstractions` | the trigger row, the writer and the in-process handler contract, with no dependencies                                     | layers that owe workflows              |

The four hosting packages live together under `src/ServiceDefaults/`, apart from the services that take
them. The trigger packages are a building block rather than a default — a table, a store and a dispatcher,
named for what they carry — so they live under `src/Shared/` beside `Lembos.Core`.

The split follows what a consumer would otherwise be forced to depend on. The line that matters is the
second row: an API is an OAuth *resource server*, validating tokens and enforcing permission claims,
while Portal is an OAuth *client*, performing a code flow and forwarding tokens. Bundling
resource-server auth with the API defaults means Portal never references OpenIddict to get health
checks.

ProblemDetails is there even though GraphQL answers errors in its body, because a bad path or a health
endpoint failure still has to answer with a document rather than a stack trace.

Three decisions inside those packages:

- **Activity sources are passed in, not discovered.** A source nobody subscribes to produces null
  activities and records nothing, so what a service traces is stated where it is composed.
- **Permission policies are built on demand.** Registering one per permission could fall out of step
  with the closed set; a field asking for a permission outside it fails to build a policy rather than
  building one nothing satisfies.
- **There is no administrator bypass** in the permission handler. Administrator is a role whose
  permission set happens to be every permission a person may hold, so it satisfies a policy the way any role does. A
  bypass would stop the claim set being the single answer to "what may this principal do".

### Every listener encrypts, and the services refuse one that does not

Every request a service answers carries a credential — a bearer token, a session cookie, a client secret on
its way to the token endpoint — and a cluster network is not a trust boundary: anything running on it can
read a plain-HTTP hop. So TLS is a service default rather than an afterthought of a deployment.
`ListenersConfig` names the certificate every HTTPS listener presents, re-read when its file changes so a renewed one
is served without a restart. Outside Development a service **refuses to finish starting** with a plain listener other
than its management port, checked against the addresses the server actually bound, because only the bound address
cannot be argued with.

The certificates are the chart's: its setup job issues one for every service from a CA of its own, and every caller
verifies it against that CA. Terminating TLS at the ingress and speaking plain HTTP behind it would leave exactly the
hop this exists for. **A service mesh is the supported alternative**, stated rather than inferred:
`Listeners:EncryptedByMesh` says a sidecar or node proxy encrypts every hop to the pod, because the service cannot see
the mesh. Under the app host neither applies: the gateway terminates TLS on a loopback hop whose both ends the host
started, which is what the Development exemption is for.

### The health endpoints have a port of their own

`/health` names each dependency's state, so on the public listener it tells anybody who can reach the
ingress which database is down. `HealthChecks:Port` gives the endpoints a management listener in plain
HTTP, checked against the port the connection arrived on — a property of the socket, where a Host header is not. On
that port nothing else answers, so it can never become a plain-HTTP way into GraphQL or the token endpoint, and on
every other port the endpoints do not exist. The kubelet probes the pod directly, and the NetworkPolicies admit nobody
else to it. Unset, the endpoints answer on every listener, which is what a host under the app host wants.

On either port, a probe is not a request anybody made: neither the traces nor the HTTP request metrics count it. A probe
every few seconds would otherwise be most of a quiet service's requests, and would dilute every service's error rate and
latency.

Nor is a stream a request. A WebSocket, the Portal's circuit among them, and a response of server-sent events, a GraphQL
subscription among them, stay open as long as their reader does, and counted as requests they put a service's latency
at the top bucket. They are counted on the `Lembos.Http` meter instead: `lembos.http.streams.active` for those open
now, and `lembos.http.stream.duration` for how long each stayed open, by type and route.

### A Temporal caller presents a credential

The frontend is where workflows are started, signalled and terminated, and every cross-service write is one
([ADR007](./adr007-execution-and-synchronization.md)). An anonymous caller is therefore anybody who can dial
it. `TemporalConfig` carries what the frontend checks — a client certificate under mutual TLS, or a Temporal Cloud API
key — with the CA the frontend's certificate chains to, and outside Development a service with neither refuses to
start, naming both keys.

A host that runs workers waits for Temporal before it starts them. A fresh install, or a Temporal restart, brings the
Worker up first, and every queue's worker failing on a refused connection used to stop the host and restart its pod
until Temporal answered. The host's starting phase now asks Temporal until it answers, for up to three minutes, naming
the address and the reason each time; past that it gives up and the pod restarts. A service that only starts workflows
does not wait: its triggers are tried again until Temporal takes them ([ADR007](./adr007-execution-and-synchronization.md)).

### Migrations are applied at startup

The service applies pending migrations before reporting ready, and refuses to start if they fail.
Running against a schema it was not built for corrupts data rather than merely failing.

Two replicas starting together both attempt it, which Postgres serialises through the migration
history table's lock. Design-time tooling is detected and skipped, so a migration can be generated
without a database running.

---

## Consequences

### Positive

- A caller traverses instead of round-tripping. `component { owner { name } blueprint { name } }` is
  one request and three queries.
- One read model per aggregate, so there is no question which shape to use for which screen.
- The published artifact is a file, so a consumer references nothing of the server's.
- A document asking for a missing field fails the consumer's build, not its first request.
- A new query is a tool an AI agent can use, with its description and accepted values, as soon as it is published.
- A mutation's refusal is typed: a client tells a validation failure from a rule it broke or a lost race by the error's
  type, and a typed error for one rule can join later without breaking anyone.
- A caller paging a list while rows are added neither skips a row nor sees one twice, and still gets the numbers of the
  pages near the one in view.
- What the community builds against carries no operation it can never call, and the Worker's operations
  change with the Worker without anybody else's client noticing.
- The permission on a field comes from the request it dispatches, so the two cannot disagree.
- A request too costly or too deep is refused before it reaches the database, and a loop of invented tokens cannot
  become a load test of Identity.
- A deployment that forgot a certificate or a Temporal credential does not come up half-protected: the
  service names the key and stops.
- With `Identity:InternalUrl` set, an outage of the load balancer or the ingress controller does not stop the API
  authenticating requests.

### Negative

- **The surface is hand-authored.** Every operation is a resolver, and nothing makes one appear when a
  command is added. `SchemaSurfaceTests` turns that from silent into loud, which is the best available
  answer and still a cost a derived surface would not have. A rename in the Application layer also renames a schema
  type; the exported-schema gate makes it a visible diff, and it is still a hazard a hand-written schema document
  would not have.
- **Cost is estimated, not measured.** The analysis prices a list at its assumed size and a resolver at
  a flat rate, so the budgets bound the shape of a request rather than what it does to the database, and
  a caller's window is sized in the estimate's units.
- **Windows are per replica.** Behind N replicas a caller can spend up to N windows, so scaling the API out
  raises every caller's effective budget with it.
- **The exemption trusts the Portal's client.** Anything that obtained a token issued to it — its secret
  handed elsewhere, another client registered under its id — would be exempt too.
- **Every mutation selects through its payload.** A client reads `createApi { api { id } }` and its `errors`, not
  `createApi { id }`, and must read the errors: a refusal no longer fails the request, so a client that checks only
  GraphQL errors takes a refused mutation for a done one.
- **A cursor cannot open a far page.** A client reaches page 9 from page 2 through the pages between, and a link to a
  page holds an opaque cursor rather than a number alone.
- **Every listener is TLS**, so the ingress controller has to speak HTTPS to the services and verify them.
  The chart configures ingress-nginx and Traefik, and Gateway API through `BackendTLSPolicy`; another
  controller takes its equivalent from the deployment's own ingress annotations.
- **Generated tools are many.** Somebody who may read everything is offered about a hundred, and a tool that loads every
  description at once spends a good part of its context on them. A short set written by hand would cost it less.
- **The public schema has no subscriptions.** A person's own tool cannot hold a stream; a CLI following a step pages
  its transcript by query (`stepTranscript`).

---

← [ADR008: Orchestrator Application Layer](./adr008-orchestrator-application-layer.md) · [Index](./README.md) · [ADR010: Directory-Sourced Onboarding](./adr010-directory-sourced-onboarding.md) →
