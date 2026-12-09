---
name: add-operation
description: >-
  Add or change an Orchestrator operation end to end — command or query record and its handler,
  permission, validator, request mapping, read store, GraphQL field, DataLoader, exported schema,
  client operation, and tests — following ADR008 and ADR009. Use when adding a mutation, query,
  GraphQL field, read model field, or "a new endpoint" to the Orchestrator, or when renaming one.
---

# Add an Orchestrator operation

An operation crosses five projects. The guard tests fail on anything forgotten, but finding out from
them is slow — work through this list instead. Read ADR008 once if you have not; the rules below are
its summary, not a substitute.

Use the Api slice as the model; it is complete and typical:

| Layer                            | Reference file                                                                                                           |
|----------------------------------|--------------------------------------------------------------------------------------------------------------------------|
| Commands                         | `src/Orchestrator/Lembos.Orchestrator.Application/Catalog/Apis/ApiCommands.cs`                                           |
| Queries, models, read-store port | `src/Orchestrator/Lembos.Orchestrator.Application/Catalog/Apis/ApiQueries.cs`                                            |
| Validators                       | `src/Orchestrator/Lembos.Orchestrator.Application/Validation/CatalogValidators.cs`                                       |
| Read store                       | `src/Orchestrator/Lembos.Orchestrator.Infrastructure/ReadStores/Catalog/ApiReadStore.cs`                                 |
| DI                               | `src/Orchestrator/Lembos.Orchestrator.Infrastructure/DependencyInjection.cs`                                             |
| GraphQL                          | `src/Orchestrator/Lembos.Orchestrator.GraphQL/Catalog/Apis/` — `ApiMutations`, `ApiQueries`, `ApiNode`, `ApiDataLoaders` |
| Client                           | `src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Public/Operations/Apis.graphql`                                     |

## 1. Decide what it is

- **Command** — changes state. Returns the affected aggregate's id (`ICommand<TSelf>`).
- **Query** — reads. Never writes, never touches a repository or the unit of work.
- Does the domain already have the method? If not, do `change-domain-model` first: the handler
  calls a domain method, it does not implement the rule.
- If a screen would need **two** commands to be atomic, that is one missing command (ADR017).

## 2. The contract and handler — one file

Add to the module's `<Aggregate>Commands.cs` or `<Aggregate>Queries.cs`, request record immediately
above its handler:

```csharp
[RequiresPermission(PermissionNames.CatalogApisWrite)]
public sealed record DeprecateApiCommand(Guid Id, string Reason) : ICommand<DeprecateApiCommand>;

internal sealed class DeprecateApiCommandHandler(
    IApiRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecateApiCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DeprecateApiCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var api = await CatalogHandlerSupport.LoadReachableAsync(
            repository.GetAsync, ownership, request.Id, ApiHandlers.EntityType, cancellationToken);

        api.Deprecate(request.Reason, actorId);
        repository.Update(api);
        return api.Id;
    }
}
```

Rules:

- `[RequiresPermission(PermissionNames.X)]` on every request. A new permission is a `Lembos.Core`
  change — add the constant to `PermissionNames`, a static plus its entry in the `All` list in
  `Permission`, grant it in `BuiltInRoles`, and document it in
  `docs/domain/organization/permission-reference.md`.
- Declare `ICommand<TSelf>` / `IQuery<TSelf, TResponse>` from `Application.Common` — never DispatchR's
  interfaces directly. Handlers are `internal sealed`; DispatchR finds them by assembly scan.
- **Ownership reach** (ADR006 layer 2) is checked in the handler after load — `LoadReachableAsync` or
  `ownership.EnsureReachesAsync`. Skip it only for recording observations from the Worker.
- **Closed sets arrive as strings**; parse with `RequestMapping` (`ToEnum<T>(value, "field name")`,
  `ToFilter<T>` for a list filter, `ToQualifiedName`, `ToLifecycleStage`…). Never `Enum.Parse` in a handler or a read
  store. Mark the property, or the filter's property, `[property: AcceptedValues(typeof(T))]`, and a query's argument
  `[AcceptedValues(typeof(TheFilter), nameof(TheFilter.Prop))]`; `SchemaSurfaceTests` fails a parse whose field lists
  no values.
- **No `SaveChanges`** — `UnitOfWorkBehavior` commits commands. Call `repository.Add/Update/Remove`.
- **Idempotent when an activity calls it**: if the aggregate is already in exactly the requested
  state, return without touching it. Counters use compare-and-set. Never key on `ConcurrencyToken`.
- A query reads through a read store (`I<Aggregate>ReadStore`) or, when it must ask the aggregate a
  question, a Domain `I<Aggregate>Reader`. Narrow in SQL, then ask the aggregate — never re-express a
  domain rule as a SQL predicate.
- Read models are named `…Model` (or `…Dto` for nested shapes), never `…Response`.
- A list is `ListXQuery(ListXFilter Filter, PagingArguments Paging)` returning GreenDonut's `Page<T>`
  (`GreenDonut.Data.Primitives`, allowed in the Application layer). `ListXFilter` is a plain record of the filters,
  with no paging and no `[RequiresPermission]`: the query carries that (ADR009).

## 3. Validator — shape only

Add an `AbstractValidator<TRequest>` in `Application/Validation/<Module>Validators.cs` using the
shared rules (`RequiredId()`, `QualifiedName()`, …). Required, length, range. Do **not** re-list
closed-set members or check existence — that is the mapper's and handler's job, where the message
can name what was expected.

## 4. Read side (queries and new read-model fields)

- Port: a method on the interface in `Application/<Module>/<Aggregate>/<Aggregate>Queries.cs`.
- Implementation: the `internal sealed` class in `Infrastructure/ReadStores/<Module>/`. Use
  `AsNoTracking()`, and map domain → model in Infrastructure (the only layer that sees both).
- A list reads a keyset page: one private `Listed(query)` that filters, includes and orders by the list's sort key and
  then `ThenBy(x => x.Id)`, read with `.ReadPageAsync(paging, ct)` and mapped with `page.MapItems(paging, Map)` so each
  model keeps its entity's cursor. A filter only the aggregate can answer pages in memory with `ToKeysetPage`
  (`CredentialReadStore`). Add a test beside `ReadStores/KeysetPagingTests`: a row added before the cursor neither
  repeats nor skips a row.
- Converted JSON columns are materialized and mapped in memory, not projected in SQL.
- Prefer `Include` over `SelectMany` projections that need SQL `APPLY` — tests run on SQLite.
- A new read store / repository / reader is registered in `Infrastructure/DependencyInjection.cs`.
  A reader resolves to its repository instance (`provider.GetRequiredService<I…Repository>()`).
- A new interface in `Application/Abstractions` must also be added to
  `ContainerCompositionTests.EveryApplicationAbstractionIsAccountedFor`, and to ADR008 if the host
  must supply it.

## 5. GraphQL field

In `src/Orchestrator/Lembos.Orchestrator.GraphQL/<Module>/<Aggregate>/`:

- **Mutation** — a method on the `[MutationType] static partial class <Aggregate>Mutations`, attributed
  `[Operation<TCommand>]`, taking `TCommand input` and `HostErrorMappings host`, and returning
  `MutationPayload.RunAsync(host, async () => { … }, <Type>Payload.Of, <Type>Payload.Refused)`. The body sends the
  command, then **re-reads by the input's id** and returns the model (only `create…` uses the returned id). Follow the
  existing `Reread` helper. A type with no payload yet gets a `<Type>Payload` record beside its mutations, as
  `ApiPayload` is (ADR009); an id is `IdPayload`, a count `CountPayload`.
- **Query** — a method on `[QueryType] <Aggregate>Queries` with `[Operation<TQuery>]`. A list is a connection,
  named for the list (`apis`): `[UseConnection(IncludeTotalCount = true)]`, a `PagingArguments paging` parameter, and
  `new PageConnection<TModel>(page)` (see `GetApisAsync`). There is no offset paging; a work list the platform's
  machines sweep takes a `take` size instead (ADR009).
- **Related entity on a model** — a resolver on `[ObjectType<TModel>] <Aggregate>Node`, with
  `[FieldPermission(PermissionNames.X)]` for the *related* entity's read permission, resolved through a
  `[DataLoader]` (batched by-ids on the read store) — never a per-row query.
- Root fields are flat (`api`, `apis`, `createApi`), not namespaced.
- **Its `<summary>` is the field's description in the schema**, and the command's and model's summaries and `<param>`s
  describe their input and type (ADR009). Write them for a client: what it does and what comes back, never how the
  handler works. That goes in `<remarks>`, which stays out of the schema.
- A contract deliberately not exposed yet goes in `tests/Orchestrator/Lembos.Orchestrator.Api.Tests/PendingOperations.txt`
  instead — and comes out of it when exposed.

## 6. Export the schema

```bash
./scripts/export-schema.sh
git diff -- contracts/ src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/
```

Commit the diff. Read it: renaming a command renames a schema input, which breaks consumers. An operation whose
permission is internal (`InternalPermissionNames`) appears in `Internal/schema.graphql` only; the public schema, and
its copy in `contracts/`, leave it out (ADR009).

## 7. Client operation

For the Portal, add the `query`/`mutation` to
`src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Public/Operations/<Aggregate>.graphql`, selecting only the fields the page
renders. A mutation selects its payload's value and its refusals: `createApi(input: $input) { ...PayloadErrors api { id } }`.
StrawberryShake generates `IOrchestratorClient.<Name>` on build. Then continue with `add-portal-page`.

For the Worker, or a read the Portal makes as its watcher, add it to
`…/GraphQL.Client/Internal/Operations/<Aggregate>.graphql` instead: the internal client, `IOrchestratorInternalClient`,
is generated from the internal schema and is visible to the Worker and the Portal alone. The Worker reads a mutation's
result with `result.EnsureNoErrors(data => data.<Mutation>)`, which throws a refusal in the payload as it throws a
GraphQL error.

## 8. Events that imply work

If the domain method raises an event that must reach another service (Identity, a run), add an arm
to `WorkflowTriggerMap.For` in `Application/Automation/Triggers/WorkflowTriggerMap.cs` and a case to
`WorkflowTriggerMapTests`. Never a domain-event handler (ADR008).

## 9. Tests

| What                                 | Where                                                                                                                                      |
|--------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------|
| Domain rule                          | `tests/Orchestrator/Lembos.Orchestrator.Domain.Tests/Aggregates/<Module>/`                                                                 |
| Handler behavior, reach, idempotence | `tests/Orchestrator/Lembos.Orchestrator.Application.Tests/<Module>/` — construct the handler directly over `OrchestratorDatabase` (SQLite) |
| Read store mapping/paging            | `tests/Orchestrator/Lembos.Orchestrator.Application.Tests/ReadStores/`                                                                     |
| Repository round trip                | `tests/Orchestrator/Lembos.Orchestrator.Application.Tests/Repositories/`                                                                   |

Assert against a **second context** (`_database.NewContext()`) so the test proves the write landed.

## 10. Verify

```bash
dotnet build Lembos.slnx
dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Application.Tests
dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Api.Tests
```

Then the `ci-check` skill. If the change is user-visible, add it to `docs/features.md` and the
module's `docs/domain/<module>/behaviors.md`.
