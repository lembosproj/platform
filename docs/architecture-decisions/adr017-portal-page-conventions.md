---
id: adr-017
title: "ADR017: Portal Page Conventions"
# prettier-ignore
description: Architecture Decision Record (ADR) for the conventions every Portal page follows so a screen cannot misrepresent what the server said.
---

## Context

A UI over a control plane is where the model's care either shows up or is thrown away. The domain
distinguishes drift from failure ([ADR005](./adr005-delivery-model.md)), a
policy refusal from a fault, and an unevaluated guardrail from a passing one
([ADR006](./adr006-three-layer-authorization.md)). A screen that renders all of those as a spinner
and a red toast has discarded the expensive part of the model.

The most damaging bug class in a platform UI is not a crash but a **screen that lies**:

- an empty list that was actually a failed fetch,
- a button that 403s on click,
- a form reporting success for a command the server refused,
- a page that renders on in-app navigation and 404s when opened from a link.

Every one of those looks like working software to whoever wrote it and whoever reviewed it. None is
caught by a test asserting the page rendered.

There are also dozens of pages across two applications. Conventions that live only in reviewers' heads are
applied unevenly at that scale, and here unevenly is the same as not at all: one list that cannot be told from a
failure is enough.

---

## Decision

These conventions are **carried in shared components**, so following them is the easiest path and departing from
them is visible in a diff.

### Loading, failed, empty, and absent are four facts

Every page renders through `RequestState`. Loading, failed-with-retry, and empty must look different.

A wait — a spinner, or a loading outline (`LoadingSkeleton`, a `BusyContent`) — is drawn only once it has lasted
250 ms (`AfterAMoment`): most reads come back sooner, and a spinner drawn for a twentieth of a second and swapped for
the content reads as a flash on every change of tab. A page fades in briefly as it arrives, and so does what a tab
holds as the tab is picked, so rows that arrive a moment later land in a pane that is still appearing. A sheet is
left out of the fade.

A detail page has a fourth state: an id in the URL that names nothing is a request that *succeeded*
and returned null. Shown as a failure it invites a retry that can never work; shown as a spinner it
never resolves. It is its own state, and it says the link is stale.

### The server's message is the message

A command's result reaches the page as a `MutationOutcome`. Its `Message` is already written for a caller — a
policy's authored refusal, or which field failed validation. It is shown as-is, never replaced with "something went
wrong". For a validation failure, its `FieldErrors` bind to the form's per-field errors.

The Orchestrator maps its errors deliberately
([ADR009](./adr009-api-surface-and-service-defaults.md)); a generic toast discards that at the last
hop.

### Gate on permission, never on role

Actions are wrapped in `PermissionView` with a `PermissionNames` constant, the same permission the
contract declares. Roles are display containers whose permission sets are editable at runtime
([ADR006](./adr006-three-layer-authorization.md)), so a UI keyed on `"Maintainer"` shows the wrong
thing the moment a role is re-scoped.

The affordance is **hidden, not disabled**. A disabled control invites a click and explains nothing.

**Hiding is not enforcement.** The Orchestrator refuses the request regardless, which is both why
hiding is safe and why a page must still handle a 403 it did not expect.

The gate lives in the Portal, not in `Lembos.Components`. The shared library is rendered by Identity
too, and Identity *issues* these claims rather than consuming them to decide what to draw. Anything in
`Lembos.Components` must make sense to both applications, and anything that knows what a permission
means belongs to the Portal.

### Paging is server-side, and a filter change resets it

Pages pass `skip` and `take` and read `totalCount` from the result. Never fetch everything and page in the browser.

Changing a filter resets to page one. Keeping the page number across a narrower search shows an empty
page of results that do exist.

### One command per user action

If a screen needs two commands to be atomic, that is a missing contract, not a UI sequence to write. A
partial failure halfway through leaves state nobody asked for, and the UI is the one place with no
transaction to roll back.

### The model's distinctions survive to the screen

Where the domain separates two things, the page separates them:

- **Drift is not failure.** A workload instance running the right version while unhealthy has an
  application problem; one red badge for both sends someone to redeploy correct code. Not yet observed
  is a third state: an instance nothing has acted on is not known to be healthy. Out of date is a fourth, and not
  drift either: what runs is not what it is asked to run with — a release under way or one that did not finish,
  inputs that moved on — and a deploy would change it. The page draws the server's verdicts (`drift`): out of date
  in the info colour, drifted as a warning wherever it is drawn, and the error colour only for what failed. A drift
  check that found drift reads "Drifted", never as a failed check. Drift reads "not checked" until a check has run,
  because drift is what a check finds, and an instance without drift reads "no drift" — never "in sync", which
  reads as Argo CD's sync. Check for drift is offered where the server says it can be asked (`canBeChecked`), and
  otherwise the page says why not. Where inputs or resources differ from what stands, the page shows what differs
  beside what stands, from the server's comparison: a value that is the same on both sides, written twice, hides
  the one that is not.
- **Undecided is not denied.** An unevaluated policy rule has not passed.
- **A refusal is not a fault.** A deployment blocked by policy or awaiting approval is doing what it
  should; rendering it as an error sends someone to debug a working guardrail.
- **A value with one shape per type is written in its type's own fields.** A credential and a target's connection are
  sent as one member per type (ADR009), so their sheets keep a draft of the type chosen — a `CredentialDraft`, a
  `TargetConnectionDraft` — edited by that type's fields component, and start a new draft when the type changes. A sheet
  never offers a field the server would refuse, and a field one type had is not sent as another's. What a page reads of
  a type — its names, whether it holds a secret, what it opens, how it is rotated — is that type's descriptor
  (`CredentialTypes.Of`, `TargetTypes.Of`), found by the type a value is read with, rather than one switch per question.

### A page declares exactly the fields it renders

Each page owns its own operation — its own selection — in the `.graphql` documents of
`Lembos.Orchestrator.GraphQL.Client/Public/Operations`, grouped one file per aggregate and checked against the public
schema beside them at build time by StrawberryShake. Where several pages render the
same shape through one shared component, the shape is a **fragment** the component is written against, so
the generated type is shared rather than mapped by hand on every page.

A subject's **Activity** tab is the main example. Every subject with work at instances, and every subject that is
checked, has one (`ActivityTab`, in `Shared/Workflows`): one operation (`GetActivity`), a row per workflow through
one fragment (`ActivityRowFields`), and the server's count of each workflow type for the chips above the rows.

- **A subject lists its own work.** An environment's tab leaves out the work of the components and resources in it,
  which changes far more often and is theirs to list. A build has no Activity tab: its releases are its component's
  work, and its Overview links to them there.
- **A check is work like any other**, so it is listed and opened as work, with its steps and their logs. A subject
  the server says nothing checks (`canBeChecked`) — a webhook's signing key — has no Activity tab and no Check now.
- **A row says what the work is**, who started it, the facts the server gives, and how it stands in the words of its
  type ("Approval needed", "Deployed"). A check that ended says the server's answer ("Reachable") in place of
  "Succeeded", in the colour of whether it passed: a check that found its target unreachable has succeeded as work.
  A row offers no actions: Retry, Abandon and the approvals are in the details, where the reader sees what they act
  on.
- **One details view serves every workflow type** (`WorkflowDetails`, through `GetWorkflowDetails` and
  `WorkflowDetailFields`): a head, the graph laid out from the server's nodes, edges and boxes (`WorkflowGraphView`,
  drawn by `GraphDrawing`), and the group open with its steps, each step in one frame (`WorkflowStepFrame`). A spec
  version's release path is drawn by the same view (`DeliveryDesigner` hands it a `GraphShape`), so the path an
  author designs and the release that walks it have one shape. An environment's entry gate shows what a release is
  asked there, as the server works it out ([ADR015](./adr015-releases.md)): the info colour where promotion-time
  policy applies, the warning colour where every release stops (frozen, suspended, or refused by a policy).
- **Approvals are chosen one policy at a time**, because each policy is agreed to on its own
  ([ADR006](./adr006-three-layer-authorization.md)). Each row offers Approve or Reject where the server says the
  reader may decide, or the server's reason they may not (`cannotApproveBecause`). Nothing is chosen for the reader,
  and one Submit sends every choice together, with a reason that a Reject requires.
- **A cancelled step or attempt is grey**, as work that did not run: it was stopped on purpose, which is neither a
  failure nor something to wait for.
- **Where the details open depends only on the screen's size**: beside the list on a wide and tall screen, otherwise
  as a sheet over it. So a link opens the same thing on every screen. While a workflow is read, its details draw
  their own outline (`WorkflowDetailsSkeleton`) rather than a spinner.
- **With nothing named in the address, the view follows the work**: the group it waits on, else one that failed,
  else one running, and in a group the step at work. Naming a group or a step in the address holds it there. The
  links are built in one place (`WorkflowLinks`), so a notification, an email, the home page and a page band open a
  workflow the same way.

The action at the head of a list — New release, New version, Add webhook, Check now — is one part, `ListHeadButton`.
Settings that hold every release, such as a component's suspension, are in the page's Actions.

A Portal type that reads something for a page is a `…View` (`SpecDeliveryView`, `LevelRowView`), never the domain's
name for the thing. One trap: StrawberryShake names a type nested inside a fragment after the first query that spreads
it, so shared code reads the elements through the nested fragment's own interface (`IWorkflowStepFields`).

**The selection is the contract.** Adding a column means adding a field, and a field the schema does
not have is a build error rather than a null at run time. A page also fetches nothing it does not
display.

Three alternatives are rejected:

- **Hand-written query strings** move every mistake to run time. A mistyped field or a renamed type
  becomes an error the user sees rather than one the build catches.
- **One shared operation per module** reintroduces over-fetching: a shared selection grows to the union
  of what every page needs, and no page can then be read to find out what it displays.
- **Generating the UI from the schema** would render one form per type and discard every distinction
  the section above preserves.

That last rejection is about *this* schema. Two screens do generate fields: the spec version builder and the
environment version's value sheets render each **input** the selected blueprint version leaves to them from that
input's **type**. The type is a JSON Schema fragment the platform does not own and could not have written a page for,
since a blueprint author defines it and a third-party chart defines it differently. Generating there is the only
honest option. The rest of those screens — placement intent, the release graph, slots — is the platform's own model
and is authored by hand-written fields, which is the same rule applied in both directions. The GraphQL schema is the
opposite case: the platform's own model, whose distinctions the pages exist to preserve. **Generate from a contract
somebody else wrote; never from your own.**

An entity page needing facts from several aggregates asks for them in **one** document, not several
([ADR016](./adr016-portal-presentation-modules.md)). Three queries are three spinners resolving at
different moments on one screen.

If a screen needs data no query returns, that is a schema change and its own PR: add the field, export
the schema, then the operation, then the page. Never a client-side join over several calls.

### A module assembly is registered twice

A Portal module assembly is added to `PortalModules.Assemblies` and consumed in two places: by
`MapRazorComponents(...).AddAdditionalAssemblies(...)` for endpoint discovery, and by the `<Router
AdditionalAssemblies>` parameter for navigation inside an established circuit.

With only the Router's, a module page renders when reached by in-app navigation and 404s when opened
directly, refreshed, or linked into — which passes every manual check that starts from the home page.

### Credentials never touch an interactive circuit

Identity's account pages are static server-rendered forms (`[ExcludeFromInteractiveRouting]`), not interactive
components. An interactive form carries the password over the SignalR connection and holds it in server memory for
the circuit's lifetime.

Authentication failures say nothing specific. "Email not found" and "wrong password" are different
answers, and telling them apart turns a sign-in form into an account enumerator.

### What is in view lives in the URL

A page rendering one of several versions carries the one in view as a query parameter. Every versioned page does
(`VersionedEntityDetailPageBase`). The version rows link to it rather than calling a click handler, so a link can be
middle-clicked, copied, and pasted into a review.

"What did this declare when that instance was deployed" is a question people answer by sending each
other links, and a page that can only render whatever is current cannot be linked to an answer.

A stale link falls back — to the version in force, then to the newest — rather than rendering an empty
page, so a withdrawn version lands the reader on what is current instead of on something that looks
broken. A link to a workflow that is no longer kept — a notification's, a webhook's — says so, and why
(`removedWorkflow`, read from the audit trail that outlives it): "This drift check is no longer kept", with the
retention rule and when it was made, rather than that nothing is there. Only where the trail has nothing either does it
say the link may be stale.

The open tab and the open dialog are query parameters too, written as words: `?tab=audit`,
`?dialog=rename`. A tab is named rather than numbered because positions move — a tab shown only for some
entities shifts every tab after it — and a numbered link then opens the wrong one without saying so. Tab
names are `TabKeys`, so one page can link to another's tab.

Every dialog is an address, not only the ones about the page's entity: a list page's "New …", a version's
Publish, a row's Remove, a slot's Tear down, a group's Cancel. A dialog about one of several things names
it in `for` — `?dialog=withdraw-version&for=1.2.0`, `?dialog=teardown-slot&for=eu-west` —
by the identity a person holds (a tag, a slot's name) where there is one. A link to a row that has
gone opens nothing. A component inside a page — a tab, a slot's panel, a group's steps — declares and opens
its own dialogs from the same address; the page drops a key that nothing on screen declares, so the address
never claims a dialog is open when none is. A drawer that acts as a dialog, such as a new release, is opened
the same way.

A dialog route carries the permission its action is offered under — the one the button's `PermissionView`
names, which is the one the command declares — and the type does not allow a route without one. An address
reaches the dialog without passing the gate that hid the button, so the route applies the gate itself: a
reader without the permission gets the page, and the key leaves the URL.

A list tab's filters and page are query parameters too, with the names its module's list page uses — the
audit trail's are the audit log's (`event`, `actor`, `from`, `to`) — and its dates are whole days in the
reader's time zone. Changing tab drops `page`, which belongs to the tab it was set on.

A workflow open on a subject's Activity tab is `?tab=activity&workflow=…`, with `attempt`, `group` and `step` naming
what is open in it, and the rows narrowed by `type` and `status` and paged by `page`. Opening another group drops
`step`. The URL always names the step on screen: with none named, the details write the one they open on. A link to
a slot goes through `EnvironmentLinks.Slot`, which opens the Allocation tab with it. The audit log links each entry
to what it names, and a workflow's entry to its subject's Activity with the workflow open (`workflow` on each entry,
worked out by the server).

### Repeated page mechanics live in the base classes

`LembosComponentBase`, `LembosPageBase`, `EntityListPageBase<T>` and `EntityDetailPageBase<T>` carry what
every page does the same way: breadcrumbs, query-parameter state, the fetch/loading/failed/not-found cycle,
the open tab and the open dialog. A component that opens dialogs derives from `LembosComponentBase` and
declares them in `DialogRoutes`, as a page does. Anything a second page would copy — opening a dialog and reloading
on success, a confirmation, a version switcher, following a group's live log — belongs there or in a `Shared`
component, not in a page.

A detail page takes the common commands — rename, description, owner, archive and restore — from the base by
supplying only the command. A page about something with versions derives from
`VersionedEntityDetailPageBase<TEntity, TVersion>`, which carries the version in view and its fallback. A reference
to another entity is an `EntityRef` — a link to what it names, never an id prefix nobody can click — and an elapsed
time is `RelativeTime`.

### A detail page is a header, a band and tabs

Every detail page has the same three parts: the `PageHeader`, carrying the entity type's glyph in its colour
(`EntityType.Color`); a `StatusBand` of figures for what changes — delivery, versions, verdicts — on the pages
that have such state; and tabs, each one box that reaches the bottom of the window and scrolls inside.

- **Overview** opens with the entity's relations as `RelatedLink` tiles — owner, parent, system, blueprint —
  each a link to the other side, then its own facts as a `PropertyList` of tiles. A relation written as
  text is a dead end; the owner is a group with a page of its own. For the same reason, who created and last
  changed it, and who did each thing in the audit trail, is an `ActorLink`: a link to the person's user page
  for a reader who may open it, plain text for a service account, which has no page. Long values read by machines —
  a build's digest, its coordinate, its commit — are a plain `PropertyList`, a value a row, each a `CopyableValue`:
  shortened, whole on hover, copied whole, and a link where it has a page of its own.
- **A tab that is a list** is a `ListPanel`: a head with the title, the count and the actions; the filters as a
  toolbar beneath; the rows flush, with the column headings held at the top. Versions, releases,
  dependencies, contents, instances and the audit trail all take this shape, and a list is filtered and
  paged in its tab, never finished in a dialog over it.
- **Filters are pills, and nothing-to-show is one state.** A list's facets are a row of pills in its
  toolbar — type chips, `FilterMenu`, `FilterToggle`, and `FilterPopover` for a typed or searched value —
  never a row of form fields. On a module's list page the same pills sit in the rail under the entity types. Every
  empty list, queue or tab is drawn by `EmptyState` (which `RequestState` uses too): a glyph, a title, what would put
  something there, and the action that does.
- **A row is one link.** The row's name is a `row-link` anchor stretched across the row, so the row opens
  what it names wherever it is clicked, while staying an anchor the keyboard reaches and a middle-click
  opens. Any other link in the row keeps its own target. List pages and list tabs both work this way.
- **The page's actions are its Actions menu** (`EntityActionMenu`), each a dialog in the address. An action that ends
  something is there too, marked destructive, never a button on a card. An action that only asks needs no dialog: an
  instance's Check for drift starts the check at once. An action the server would refuse now is shown disabled with
  the server's reason (`drift.cannotBeCheckedBecause`, `cannotBeTornDownBecause`), and its dialog's link opens
  nothing, so nobody types a reason for a request that will be refused. Work an action starts opens where it is
  followed, in the subject's Activity.
- **A reference is named, never an id.** What a page shows of another thing is its name, a link away: an instance
  names the spec version and the environment version that placed it by their tags (`specVersionTag`,
  `environmentVersionTag`); a deployment names its artifact and the work that made it (`madeBy`); a state lock names
  the work holding it (`holder`). Where the reader may not read the thing, the page says so rather than showing its
  id.
- **The relations map is drawn as a workflow's graph is** (`RelationsMap`, last on the Overview of a domain, a system,
  a component, a resource, an API and a group), with the same drawing (`GraphDrawing`) and no graph library.
  Containment is a box inside a box; what depends on the page's own thing stands on its left, and what it depends on
  or consumes on its right. Each thing links to its page, and every page draws the map around its own thing, so
  going to a neighbour shows the same picture with the neighbour in the middle. Where side by side does not fit, the
  map stacks rather than scrolling sideways.

### A version is edited where it is read

Blueprint, environment, API specification, policy and spec versions are drafts from their first moment. **New
version** is a small sheet asking for a tag and what to start from; confirming it stores the draft and opens it in
the version view, which renders a draft with the same cards a published version shows, under a band saying it is
unpublished.

The table of versions says of each when and by whom it was published or started, where it is in use, and why it was
deprecated or withdrawn (`VersionLine`). The facts are the server's: a version's `audit`, and its use (`runningIn`,
`builtIn`, `usedBy`).

- **Each card offers Edit while the version is a draft**, and each Edit is a sheet that saves its own section
  with its own command. A policy's approval sheet asks how many people and **From** where — the owning group, or it
  and the groups above it — and never for a permission: within that scope, only people holding the approve permission
  agree (ADR006). A list is edited **a row at a time, each row its own small sheet** opened from the row where it is
  read, and a removal is always confirmed. An order across rows, such as the slots each depends on, is set together
  on one card, which disables a choice that would make a cycle. An input is edited on its own row, never its members:
  its sheet answers an object a property at a time, a list an item at a time and a map an entry at a time, through
  shared builders (`Shared/Values`), so every version page answers a value the same way. A dependency is offered only
  where it publishes an output whose type fits the place. Below Common a layer stores only what differs: the server
  reduces it (`InputLayering.Differences`) and says where each value comes from (`instanceSpecVersionValues.values`),
  so a sheet and a CLI store the same layer. What a layer leaves unset is inherited — never the blueprint's default,
  which only Common stands on. A collection says how it lies over the layer above: merged, appended, or overridden.
  A dialog's buttons carry the icon of the action they name (`ActIcons`), the confirming one filled. There is no "save
  draft": every change is stored as it is made, which is what lets two people edit different sections without
  overwriting each other.
- **A readiness band stands where a stepper would**: per section, ready, pending, a caution or blocked. The
  server reads it — a draft version's `readiness`, one state and note per section, titled as the page titles its
  cards — and the page only draws it. The rules live with the aggregate where they need only it
  (`Blueprint.ReadinessOf`, `Environment.ReadinessOf`, `Api.ReadinessOf`, `Policy.ReadinessOf`, onto the shared
  `DraftReadiness`), and the application adds what other aggregates — or parsers the domain does not carry — say
  under the same sections (`BlueprintReadinessCheck`, `EnvironmentReadinessCheck`, `ApiReadinessCheck`,
  `SpecReadinessCheck`). **Publishing refuses from the same reading**: it is refused exactly while a section is
  blocked or pending, which `PublishRefusesExactlyWhenReadinessWithholds` pins for each aggregate, so the band, the
  publish sheet and a CLI cannot disagree. A check that has not answered is pending, never a refusal — a source not
  yet checked says nothing wrong about it — and a value that reads what no deployment has published yet is a
  caution, which never withholds.
- **Publish is a separate act**, through a publish sheet (`PublishDraftSheet`). It is always shown and is
  disabled while any section is blocked or pending, naming the first blocked section, else the first one waiting;
  a missing button would leave the reader to guess why. A page follows a waiting section (`PendingCheckPoller`), so
  the button turns on when the check reports. An environment's sheet (`PublishEnvironmentDraft`) shows the impact
  first: for each level, what publishing does there against the version in force, and what the draft's preview
  planned against the live account. The server answers with the preview that still answers for the draft, so
  reopening the sheet does not plan twice (ADR012); while it plans, Publish waits. Warnings are kept for what a row
  cannot show. A draft's tag can be renamed, because the draft exists from the first sheet and a mistyped tag must
  not mean discarding it.
- **An environment version reads its blueprint's inputs and outputs** as what the version or slot supplies beside
  what the tool would be called with, resolved against the version, its target and, at the slot level, the slot.
  An environment's Edit offers only the places its blueprint version leaves to it.

**One set of parts, not one per page.** The version head and the actions its status offers (`VersionActs`), the
empty state and the New version action, the "not the version in force" notice, notes, readiness band, publish sheet,
the inputs and outputs tables, the list sheets' frame (`ContractEditor`) and the new-version and rename sheets live
in `Shared` and take each page's command as a parameter; a page supplies what its sections mean, not how a version
reads.

**A schema is shown and entered through `Shared/Schema`, and nowhere else.** There is one reading of a JSON Schema
(`JsonSchemaNode`) and one wording (`SchemaText`). `SchemaType` says a type, `SchemaValue` shows a value in brief and
never a sensitive one, `SchemaValueEditor` enters one as its type asks — JSON only for what the schema does not say
enough about — and `SchemaTypeEditor` edits a type. A rule about a type (ADR018's annotations among them) is taught to
these once, and every page that shows or takes a value has it.

Because each section is its own sheet, a draft can be edited at any width, and no version is written in a stepped
editor: a stepper makes publishing reachable only from the end of a form.

**A row is edited in its sheet, never in the table.** The sheet already says everything about the row, and a
second place to change it would be a second way to read it.

### Dialogs are sheets

Every dialog, in both applications, opens as a sheet from the right edge: full height, its actions pinned
to the foot with the confirming one first. A centred modal covers what it is about; a sheet leaves the
list, the row or the version being acted on in view beside it. It is the dialog provider's default in the
shared layout rather than an option per call, so a dialog opened from anywhere is drawn the same way; a
dialog's own buttons belong in `DialogActions`, not in its content, or they scroll away from the foot. Once a sheet
saves, the page reads its entity again quietly, as an announcement would, so the reader keeps their place on a long
page; it goes back to its loading state only where the entity is gone or cannot be read.

A dialog opened from inside a sheet — a group's Cancel from its steps sheet, a confirmation from a form — is the
exception. A second full-height sheet would cover the first, and the reader would confirm something they can
no longer see; so it opens over the sheet it came from, which stays in view behind it under a lighter backdrop:
compact, and centred on the sheet. This is decided by what is on screen when the dialog appears
(`Lembos.Components.Sheets.js`), not by the caller, so no dialog has to know it is nested. A centred dialog whose
content is still loading is held back briefly, so it appears once, at its own size, rather than growing and moving.

### A page is not done until

- Every contract for the aggregate is reachable, or recorded as deliberately not needing a screen.
- Loading, failed, empty, and not-found each render distinctly, and failed offers a retry.
- Every action is behind `PermissionView` with the permission the contract declares.
- Where the page renders one of several versions, the one in view is in the URL and the version rows
  link to it.
- A validation failure shows per-field errors from the outcome's `FieldErrors`.
- Keyboard reachable, and every icon-only control has an `aria-label`.
- Readable at 1280px and at tablet width.
- Both themes checked. A status colour that only works in light mode is a status nobody sees in dark.

---

## Consequences

### Positive

- The failure modes that look like working software are addressed by the component a page already has
  to use, rather than by a reviewer remembering to ask.
- No page invents its own answer to "what does loading look like", so the Portal reads as one application.
- A schema change that breaks a page breaks the build, at the page that used the field, naming it.
- The distinctions the domain paid to model reach the person they were modelled for.
- Every view, tab, dialog and workflow step a reader sees can be linked to, so people can send each other the exact
  screen that answers a question.

### Negative

- **Much of this is enforced only by review.** `RequestState` and `PermissionView` make the right thing
  easy; they do not make the wrong thing impossible, and a page that renders its own spinner compiles.
  bUnit tests in `Lembos.Portal.Components.Tests` hold the shared part: the four states and retry, the
  permission gate, URL-carried tab, dialog, search, facet and page state in the base classes, and the
  not-found state of every detail page, found by its route. What a page draws once its data has
  arrived is still a reviewer's to check.
- One operation per page is many small selections, and two pages needing near-identical ones duplicate
  them.
- The four-state discipline makes a trivial read-only page more work than it looks like it should be,
  which is when it is most tempting to skip.
- Identity's static-form requirement means its account pages cannot share the interactive component
  vocabulary the rest of the Portal uses, so that code is genuinely separate.

---

← [ADR016: Portal Presentation Modules](./adr016-portal-presentation-modules.md) · [Index](./README.md) · [ADR018: Connection Checks and Source Access](./adr018-connection-checks-and-source-access.md) →
