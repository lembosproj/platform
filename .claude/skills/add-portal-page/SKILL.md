---
name: add-portal-page
description: >-
  Build or change a Portal page, tab or dialog in Lembos.Portal.Components the way ADR017 requires —
  page base classes, the four request states, PermissionView gating, a per-page GraphQL operation in
  Lembos.Orchestrator.GraphQL.Client, URL-carried state, sheet dialogs, bUnit tests — and check it
  against the "a page is not done until" list. Use for any .razor work in the Portal, new screens,
  list or detail pages, dialogs/forms, or when a page needs a field the client does not fetch yet.
---

# Add or change a Portal page

ADR017 exists because the worst Portal bug is a **screen that lies** — an empty list that was a
failed fetch, a button that 403s, a success toast for a refused command. The conventions are carried
by shared components; using them is the whole job. Read
`docs/architecture-decisions/adr017-portal-page-conventions.md` and ADR016 (modules by audience)
before a new screen.

## Where things go

| What                                               | Where                                                                                                                                              |
|----------------------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------|
| Pages, by audience module                          | `src/Portal/Lembos.Portal.Components/{Workspace,Platform,Organization}/<Aggregate>/` — `Index.razor`, `Detail.razor`, `Dialogs/`                   |
| Name, icon, route, read permission of an aggregate | `Shared/EntityType.cs` (`EntityTypes.X`, and `AllTypes` for the rail)                                                                              |
| Page base classes                                  | `Shared/LembosPageBase.cs`, `EntityListPageBase<T>`, `EntityDetailPageBase<T>`, `VersionedEntityDetailPageBase<TEntity, TVersion>`                 |
| Reusable pieces                                    | `src/Portal/Lembos.Portal.Components/Shared/` (pickers, `EntityFormDialog`, `EntityActionMenu`, `EntityRef`, `RelativeTime`, `VersionSwitcher`, …) |
| Chrome shared with Identity                        | `src/Shared/Lembos.Components` (`RequestState`, layout, theme) — nothing permission-aware goes here                                                |
| GraphQL documents                                  | `src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Public/Operations/<Aggregate>.graphql`                                                        |
| Tests                                              | `tests/Portal/Lembos.Portal.Components.Tests/` (bUnit; `Rendering/` for shared mechanics)                                                          |

Model files: `Workspace/Apis/Index.razor` (list with facets), `Workspace/Apis/Detail.razor`
(versioned detail), `Workspace/Apis/Dialogs/ChangeApiType.razor` (form dialog).

## 1. The data — one operation per page

1. Write the page's own `query` in `Public/Operations/<Aggregate>.graphql`, selecting **exactly** the fields
   the page renders. Several pages drawing the same shape through one component → a **fragment** the
   component is written against.
2. A detail page needing several aggregates asks in **one** document, not several.
3. Build — StrawberryShake generates `IOrchestratorClient.<OperationName>` and the
   `I<Operation>_<Field>` result types. A field the schema lacks is a compile error.
4. **Field missing from the schema?** Stop: that is an Orchestrator change first (`add-operation`),
   then `./scripts/export-schema.sh`, then the document, then the page. Never a client-side join.

Trap: a list nested inside a fragment is typed after the *first* query that spreads it. Shared code
reads its elements through the nested fragment's own interface (e.g. `IRunStepFields`).

## 2. The page

### List page

```razor
@page "/workspace/apis"
@attribute [Authorize]
@inherits EntityListPageBase<IListApis_Apis_Items>
```

Override `Kind`, `Facets`, `EmptyDescription`, and `FetchAsync(cancellation)` which calls the
generated operation with `First`, `After`, `Last` and `Before` from the base and returns
`(error, PagedItems.From(conn.TotalCount, conn.Nodes, conn.PageInfo, PageSize))`. The operation reads the list's
connection field (`apis`, `components`, …) and selects `totalCount`, `pageInfo { ...PageLinks }` and `nodes`; render
`<CursorPager Links="@Page.Pages" LinkClicked="@OnPageChanged" />`. Paging is server-side and by cursor; the address
carries `page`, `after` and `before`, and changing a facet resets to page one (the base does this — keep it that way).

### Detail page

`@page "/<module>/<route>/{Id:guid}"`, inherit `EntityDetailPageBase<T>` (or
`VersionedEntityDetailPageBase<TEntity, TVersion>` when it renders one of several versions). Override
`Kind`, `EntityName`, `FetchAsync`. Use the base's `ShowDialogAsync`, `ConfirmAsync`, `ReasonAsync`,
`RenameAsync`, `EditDescriptionAsync`, `ChangeOwnerAsync`, `ArchiveAsync`, `RestoreAsync` — supply only
the mutation. Anything a second page would copy goes into the base or `Shared/`, not the page.

**Always render through `RequestState`** with `Busy`, `Error`, `OnRetry="@Load"`, and `IsEmpty`
(`NotFound` on a detail page). Loading, failed-with-retry, empty and not-found must look different;
a not-found detail page says the link may be stale and links back to the list.

## 3. Actions and dialogs

- Wrap every action in `<PermissionView Permission="@PermissionNames.X">` — the permission the
  command declares. **Hidden, not disabled.** Never gate on a role name.
- One user action = one command. Two commands that must both succeed is a missing contract.
- Form dialogs use `EntityFormDialog` with `OnSubmit` returning `MutationOutcome.From(result, data => data.<Mutation>)`,
  which reads the refusal in the mutation's payload as well as a GraphQL error; bind
  per-field errors through the `errors` context (`errors.Has(Field)`, `errors.First(Field)`), keyed by
  the input's property name, with `""` for general errors.
- Show the server's message as-is. Never replace it with "something went wrong".
- Dialogs open as right-edge sheets (the layout's default). Buttons belong in `DialogActions`.

## 4. State in the URL

The version in view, the open tab and the open dialog are query parameters, managed by the base
classes. Version rows are **links**, not click handlers. A stale version falls back to the one in
force, then the newest — never an empty page.

- Tabs are named, `?tab=audit`: declare `Tabs` in render order from `TabKeys`, and link to another
  page's tab with `TabHref`/`TabKeys`, never an index.
- **Every** dialog goes through `DialogRoutes` and `OpenDialogByKey` — a list page's "New …" included.
  Each route is a `DialogRoute(Permission, Open)` naming the same permission as its button's gate, so a
  link opens nothing for a reader the button is hidden from.
  A dialog about one row names it in `for` (`OpenDialogByKey(key, subject)`, `OpenVersionDialog`) and
  its route finds the row with `ForSubject`/`ForVersion`, so a stale link opens nothing.
- A component inside the page that opens dialogs — a tab, a panel, a run's details — inherits
  `LembosComponentBase`, declares its own keys (distinct from the page's), and calls
  `OpenDialogFromUrlAsync` once its data has arrived. The page drops any key nothing on screen declares.
- A list tab's filters and page live in the URL too, under the module list page's names.

## 5. Keep the model's distinctions

Drift ≠ failure ≠ not-yet-observed. Undecided ≠ denied. A policy refusal or pending approval is not
an error. Use the existing vocabulary types in `Shared/*Vocabulary.cs` and `StatusChip` rather than
inventing colors per page.

## 6. A new aggregate or module

- New aggregate → add an `EntityType` in `Shared/EntityType.cs` and place it in `AllTypes` in rail order.
- New module **assembly** → add it to `PortalModules.Assemblies`
  (`src/Portal/Lembos.Portal.WebApp/PortalModules.cs`). Missing there, pages render on in-app navigation and
  404 on refresh or a pasted link — test by opening the URL directly.

## 7. Razor traps the build does not report

The Portal builds with the legacy Razor pipeline (`UseRazorSourceGenerator=false`), so some mistakes pass
`dotnet build` and surface only in the IDE, or fail with an error that blames the wrong file:

- **A callback handed to a MudBlazor field must match its nullability.** `MudTextField<string>`,
  `MudSelect<string>` and `MudAutocomplete<string>` take `ValueChanged` as `EventCallback<string?>`; a member
  returning `EventCallback<string>` (`EventCallback.Factory.Create<string>(…)`) is flagged by the IDE as "cannot be
  used for parameter 'callback' … because of differences in the nullability of reference types", and the build
  stays green. Two fixes, by what the receiver means: where a cleared field is an answer, change the receiver —
  `EventCallback<string?>` / `Create<string?>`, and handle `null`; where the receiver must stay non-null, coalesce
  at the boundary — `Create<string?>(this, value => Rename(value ?? string.Empty))`. Never leave the mismatch for
  the IDE to flag again.
- **Scoped CSS does not reach a child component's markup.** The scope attribute lands only on elements written in
  that `.razor` file; a `Class` passed to a component never carries it. Wrap the component in a plain element and
  reach in with `::deep` (see `EditDraftOutputs.razor.css`).
- **A lambda handed to a same-project component inside an `@code` template fails** with nonsense such as
  CS1660/CS9174. Hand it a typed member instead — `ValueChanged="@NameChanged(row)"` returning
  `EventCallback.Factory.Create(this, …)`. MudBlazor components in the same template are fine.
- **A child-content parameter named after an HTML element** parses as that element — Razor matches names
  case-insensitively, so `<Meta>` self-closes as `<meta>` — and the error points at the enclosing component
  (RZ1025/RZ1026). Name it something no element is called.

## 8. Tests

`DetailPageNotFoundTests` finds every detail page by route and checks the not-found state; base-class
mechanics are covered in `Rendering/`. Add bUnit tests for logic the page owns — view models,
vocabulary mapping, anything in a `.cs` beside the page (see `ComponentReleasesTests`,
`OverviewModelTests`).

`Lembos.IntegrationTests/Portal` opens every kind in `EntityTypes` in a browser, so a new kind's list and detail
page are visited without a change there. A new flow worth guarding across pages — a sheet that creates and edits,
say — gets a test beside `PortalSheetTests`.

```bash
dotnet test --project tests/Portal/Lembos.Portal.Components.Tests
```

## 9. Not done until

- [ ] Every contract for the aggregate is reachable, or deliberately has no screen
- [ ] Loading, failed (with retry), empty and not-found render distinctly
- [ ] Every action is behind `PermissionView` with the contract's permission
- [ ] The version in view (if any), tab and dialog are in the URL; version rows are links
- [ ] Validation failures show per-field errors from the server
- [ ] Keyboard reachable; every icon-only control has an `aria-label`; a menu's activator inside `MenuTrigger`
- [ ] Readable at 1280px and tablet width
- [ ] Checked in both light and dark themes

The visual items need the running app: `aspire start`, then `https://portal.dev.localhost:8433`. The
`playwright-cli` skill can drive it for screenshots at both widths and themes.
