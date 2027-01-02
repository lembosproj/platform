---
id: adr-015
title: "ADR015: Releases"
# prettier-ignore
description: Architecture Decision Record (ADR) for how software moves across environments — a release graph of environments frozen on each spec version, and each release one workflow laid out along it when it is made, an entry and an exit gate per environment, whose gates the Orchestrator passes.
---

## Context

Progressing a change across environments — test, then staging, then one production region, then the rest —
is something no single apply can see, so the control plane has to sequence it
([ADR005](./adr005-delivery-model.md)). That needs two things: a statement of the path, and something that
moves a release along it.

The path differs per component, because its nodes are the environments *that component's* version runs in. A release,
meanwhile, is state people act on — approve, hold, retry — for days, and the Portal reads it continuously.

Two shapes were weighed for moving it: a long-running Temporal workflow per release, which is natural for
timers; or a stored record of the release that the Orchestrator moves on whenever something happens to it.

---

## Decision

### The release graph lives in the spec version, and is generated

A `ReleaseGraph` — nodes and edges — is a value object on the `InstanceSpecVersion`, frozen at publish. A node is an
environment, entered once; an edge says only that one node follows another, or that a node is entered straight after
release. **The path says where and in what order, and nothing else.** Who has to agree before a release goes
somewhere, and what refuses it, is on-release policy's ([ADR006](./adr006-three-layer-authorization.md)) — the
same for every path into that place, which a condition an author could leave off an edge would not be. It is a graph,
not a sequence, because a production fan-out across regions branches. Invariants: acyclic, every node reachable, keys
unique, no environment named twice, every node naming an environment the version's intent resolves to. **The order
between an environment's slots is not on the path.** By default it is the environment's own, each slot naming the
slots it depends on ([ADR005](./adr005-delivery-model.md)), read when a release is laid out.

**A stage may order its own slots.** How a release spreads one version over an environment's slots is the version's to
choose: two regions the environment orders one after the other may go together for one workload, and one at a time for
another. So a version's entry for an environment may record **rounds** (`PlacementIntentEntry.SlotRounds`): each round
the slots deployed together, the rounds in sequence. They are on the entry rather than on the path's node, so a version
that walks no drawn path orders its slots too. Nothing is recorded while the author keeps the environment's order: a
release then reads that order as it stands. Rounds always name every slot the entry occupies, each once
(`SlotOrder.Fit`): a slot added goes into a last round of its own, never beside slots the author put first. The rounds
are part of what the version declares, so they count in its content hash; the order inside one round does not. An
environment's own provision keeps the environment's order.

**Production is reached from below.** Publishing refuses a path that also deploys below production yet enters a
production node straight after release: a release reaches production only once something below has run it. A path
that deploys to production alone has nothing below to go through, and is not refused. This is checked once, at
publish, where the author can still act on it, rather than on every release that would walk the path.

Nobody writes it by hand in the ordinary case. The Portal's designer draws it as stages, a node per environment
(`DeliveryDesign`, in `Lembos.Core`, so the server reads a layout as the designer draws it), shown as the graph of the
release that would walk it ([ADR017](./adr017-portal-page-conventions.md)). A version that draws none walks the path
its intent makes (below).

Components and resources walk their paths inside a **release**: one release workflow, laid out when it is made
([ADR012](./adr012-workflows.md)).

### Components and resources are released

A release carries one subject, a component or a resource, and what it ships of it:

- **A component's** is made from one build, on the component's page (`createComponentRelease`), with the spec version
  in force or one named. It is made as the person who asked, and keeps a description where its maker gives one.
- **A resource's** is made by publishing a spec version, through a trigger handled in the Orchestrator, as the person
  who published it. There is one per version: publishing the version again finds the release already made.

A release is named the same way for both: its subject, the version it ships and its revision, in the subject's
namespace — `checkout/orders-db-1-4-0-r1`, `checkout/web-1-4-2-r1`. A resource ships its spec version; a component ships
a build, named by its tag, or the start of its digest where it has none. The revision counts the releases of that
version, so a build shipped again is `-r2`, and a subject renamed away leaves its releases under the old name while a
successor named like it takes the next revision. A name is unique among releases, and a long subject's name is cut
short, never its version or revision.

Putting one placement right is no release. The version in force is redeployed there, with no name, no revision and no
path ([ADR012](./adr012-workflows.md)), and only the version already released to that placement is: a newer one comes
along its path alone.

The name is the release's identifier; a page lists the release by its title, which leaves out the subject the page
already names ([ADR012](./adr012-workflows.md)). A resource's says its spec version ("Release 1.0.0"), and a
component's its build and the spec version it ships with ("Release 1.1.0 with spec 1.0.0"): a component's build is
mostly released again with a new spec version, so the build alone would title two different releases the same. Where
the same version was released before, its revision ends the title, labelling the release ("Release 1.0.0 (r2)",
"Release 1.1.0 with spec 1.0.1 (r2)").

A release walks the path its spec version declares. A version that declares none walks one **generated from its intent**
(`StagedReleasePath`): the environments it names, a stage at a time, lowest first, environments of one stage together
and each later stage once every stage before it has finished. Walking everywhere at once would put a change in
production the moment it first met anything; who has to agree is policy's. A version that names nowhere has nothing to
walk: publishing a resource's makes no release, and a component's release of it is refused.

**Several components released together** — a system's release — is deferred, with the shape it comes back in, in
[LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery).

**An environment's version is provisioned, not released.** It goes into one environment only, its own, so there is no
path to walk and no promotion to ask for: publishing it makes a provision workflow of the environment, which waits for
its turn behind the environment's earlier work and builds the foundation, then the slots on it, in the order they
depend on each other ([ADR012](./adr012-workflows.md)). Who agrees to what it builds is policy's, on each level's plan.

**A resource is placed only by its releases.** Placing everything a version names at once would walk past what each
destination asks, so nothing else places a resource: one release per spec version, destination by destination. A
placement torn down since, or found drifted, is placed again by the next version's release.

### A release is one workflow, laid out when it is made

A release is one `ReleaseWorkflow` of its subject. It is laid out from the path as it is when it is made, and that
layout is the release's: a slot being emptied then is refused for a component and left out for a resource, a slot
declared and not built yet is laid out, a slot added later is not reached, and a slot emptied later is passed over when
its environment is entered.

Each environment the path enters is laid out between two gates, in the order the path enters them:

- **An entry gate** (`enter-` and the node's key), after the exit gates of the environments it is entered from — or
  reached as the release starts, for an environment entered straight after release. Its steps, each after the one
  before, are the Orchestrator's to pass:

  | Step          | Type               | Does                                                                                                         |
  |---------------|--------------------|--------------------------------------------------------------------------------------------------------------|
  | `policy`      | `EvaluatePolicy`   | Asks on-release policy, and waits there for the people it asks for. A verdict that blocks fails the step     |
  | `destination` | `AwaitDestination` | Waits until nothing holds the environment, then places the release there                                     |

  On-release policy is asked first because it sets the queue's discipline. The entry gate asks no before-deploy or
  before-teardown policy: each group behind it asks them of its own plan.
- **A release step group per slot** the version places there (`{node}/{slot}`), after the entry gate and the groups of
  the slots it depends on — in the stage's own rounds, where it has them, each slot after every slot of the nearest
  earlier round the release deploys to (`SlotOrder.WaitsInRounds`); else in the environment's version in force when
  the release is made, through slots the release does not deploy to. Slots depending on nothing go together as the
  gate passes. It deploys as an apply does
  ([ADR012](./adr012-workflows.md)), and its `policy` step asks on-plan and before-deploy policy of its plan; a
  component's carries the release's build.
- **A teardown step group per placement the version no longer names there** (`{node}/{slot}/teardown`), after the
  deploys there that nothing else follows, so the new placements stand before the old ones go. Its `policy` step asks
  on-plan and before-teardown policy of its destroy plan. A component's is uninstalled, a resource's destroyed with the
  grace and the snapshot its retention gives. A resource its retention protects, or that a component standing beside
  it depends on, is left standing and gets no group.
- **An exit gate** (`exit-` and the node's key), after every group of the environment. Its one step, `exit`
  (`ExitDestination`), passes as it is reached and says how many slots the release deployed to there and how many
  placements it took away. The environments after it are entered from it.

**An environment the version leaves** — off its path, where its placements still stand — is laid out the same way, keyed
by the environment's id: an entry gate of `destination` only, its teardown step groups, and an exit gate. It is
reached as the release starts.

**Its contents are fixed when it is made.** Every destination is entered with the release's build and spec version — its
path, values, chart pin and intent — so "the artifacts verified in staging are the artifacts that reached production"
is a guarantee for the declaration around the build as well as the build. A spec version published while a release is
under way reaches only releases made after it.

**Placed on entry.** A release step group names its environment and slot but no instance until its destination is
entered. When the `destination` step passes, in one save, each slot that still takes rollouts is placed — made, or
brought up to the release's spec version with its values resolved — a component's placement is
moved to the release's build, and the group is bound to the placement; a slot that takes no rollout now is passed over
with why. So no placement shows in an environment the release has not reached. The same save marks the placements the
environment's teardown groups take away as being torn down; cancelled before their destroy starts, they are kept.

**A quarantined build goes no further.** Quarantine exists to stop a build from shipping. Where a component's build was
quarantined after its release was made, the next destination's `destination` step fails, saying so; lifting the
quarantine is a decision of its own, after which a person retries. A deploy group also refuses a quarantined build when
it starts and before it applies.

### What holds a destination

The `destination` step waits, saying why, while any of these holds it:

- **The environment's releases are frozen.** A freeze is the environment's: while production is troubleshot, no
  release enters a production node, and the stages below keep taking releases. It is operational state on the
  environment rather than a version, and carries a reason. It is not a cordon: a cordoned slot takes no new placements
  but still takes rollouts to what stands there; a freeze holds those too. It holds releases only, so a freeze left on
  while the landing zone is fixed does not hold the environment's own provision.
- **The subject's releases are suspended there.** Suspension is the subject's, set on its spec — every environment, or
  only the environments and stages named, so production can be held while the stages below keep taking the releases
  that test the fix — with a reason, until it is resumed. It holds the release in view and the next one made alike.
- **The environment is being built.** While a provision of the environment has not finished building the foundation or
  a slot the release deploys to there, the environment is not entered, whatever the discipline: deploying onto a
  substrate not there yet fails for a reason that settles itself minutes later. Where a slot it deploys to is still
  not built and nothing is building it, the `destination` step waits, naming the slot: passed over, the release would
  read as deployed there; failed, the whole release would read as failed while what the stages before it deployed
  stands. The end of any work on the environment looks at it again, so the provision that builds the slot lets it go
  on, and a person may abandon it meanwhile. The draft of a spec version cautions about such a slot before it is
  published, and offers to leave its environment out of the version. A slot that takes no rollouts when the environment is entered is passed over, saying why.
- **Other work holds a placement** it would deploy to or take away.
- **What it reads is not built there.** A deploy reads its dependencies' outputs once, when its environment is entered
  ([ADR014](./adr014-input-provenance.md#which-instance-a-dependency-is-read-from)). So, in each slot it deploys to, it
  waits for the instance each reference binds to while work made before it will change that instance there. Work made
  after it never holds it, so two releases never wait on each other. Where the dependency has never been built there,
  it waits until something builds it, and the release's owners are told. A dependency that binds to no instance fails
  the `destination` step, saying where it is placed. The end of the dependency's work passes the destinations waiting
  for it.
- **Its queue.** An environment takes one release of a subject at a time. The queue is read from the subject's other
  release workflows that enter the same environment; releases of different subjects wait on each other only through
  what one reads of the other. A release still waiting for its approvers holds nothing, so two releases may both wait
  on people and the first agreed to goes first.

**What a freeze or a suspension holds.** Nothing waiting at the destination may be agreed to either — neither the
destination's approval nor the plan review of a deploy behind it: approving is what lets something deploy, and agreeing
meanwhile would deploy the moment it was lifted, on a decision taken before whatever it was held for was understood.
What is already applying finishes. The API says why beside each approval it holds. Work started by hand is not held: it
is how somebody troubleshoots.

How a destination's queue behaves is a **policy's**, set on a `OnRelease` version — shown and chosen on the policy's
page — and scoped like any other. The narrowest scope wins. Of two equally narrow, In order wins over Newest wins,
because deploying every release in turn loses nothing somebody meant. Of Newest wins and Alongside, Newest wins decides,
because it still keeps one release at a time on the destination:

| Discipline | Does                                                                                     |
|------------|------------------------------------------------------------------------------------------|
| NewestWins | The default where no policy says otherwise: a newer release supersedes every one waiting |
| InOrder    | Each waiting release goes in turn, oldest first                                          |
| Alongside  | No queue: releases of one subject deploy together, for a subject that tolerates it       |

Newest wins is the default because a waiting release is already stale: what an operator wants in production after
three merges is the third. Under it a release arriving where a newer one has been, is going or waits is
**superseded** rather than deployed over it — an older build arriving last would otherwise be a rollback nobody asked
for. **Superseded is an ending of its own**: a step, a group and an attempt can end superseded, the reason names the
newer version, the destinations after it are not entered, and a superseded attempt cannot be retried. The people its
approval asked are told it no longer waits for them.

### People act on a destination

**Policy is judged when a destination is entered.** Its `policy` step evaluates the `OnRelease` phase
([ADR006](./adr006-three-layer-authorization.md)) for the subject and, for a component, the build: a blocking verdict
fails the step. A policy asking for approvers holds the same step, counted the way a plan's approvals are: each policy
is agreed to on its own, by distinct people from its scope who hold `automation:workflows:approve`, and a person agrees
once for each policy. **Approvers are asked once per environment**, at its entry gate: the approvals given there let a
release into production, and its slots then go in their order without asking again. What policy refuses is refused at
every entry gate.

**A version's path says what each entry gate asks, before any release is made.** The server works it out per
environment from the gate's own evaluation (the spec's `entryGates`): the on-release policies that apply there,
each with who has to agree and what it checks, and any freeze or suspension. Only the build is missing, so a rule
that reads it (`artifact.is-signed`) is shown as a check made on each build. A rule on a fact no release brings to the
gate is undecided there and refuses every release, as at the gate. It is read for the spec, not per version, because
what a gate asks depends on the subject and the environment alone. It says what holds now: a release is asked again
when it reaches the gate ([ADR017](./adr017-portal-page-conventions.md)).

- `decideDestination` sends what one person decided, every policy they decide at once: agrees, or says no. A no for
  any policy ends the `policy` step rejected, with the reason it requires, and nothing after the destination is reached;
  otherwise each agreement is recorded. The person who made the release never decides it. It asks
  `automation:workflows:approve`, the permission a plan's approval asks for. `delivery:releases:promote` only suspends a
  subject's releases and resumes them.
- The people who could agree to a destination are told in their inboxes when it starts to wait for them; when a
  destination fails, whoever made the release and the subject's owners are told ([ADR019](./adr019-notifications.md)).
  The `dev.lembos.workflow.group.*` approval and failure webhooks are published for it as for a plan, with no slot
  ([ADR020](./adr020-webhooks-and-the-event-catalog.md)).
- **An approval agrees the release may go; it never approves a plan.** It is given before any plan exists. The deploy
  groups behind a destination owe exactly what policy asks of their plans, and a production plan is reviewed once it
  exists — two acts, each about what is in front of the person deciding.
- **A retry is the next attempt** of the workflow, carrying what passed; a destination or a deploy that ended without
  finishing runs again from its first step. **Abandoning** a release (`abandonRelease`, with a reason) cancels every
  group of it that has not ended; it is refused once the release reached production, and once it ended. The release
  records who gave it up, when and why, reads "Abandoned" with its reason wherever it is listed or opened, and is never
  retried: a person gave it up on purpose, and a retry would walk on as if they had not, so a new release is how it is
  taken up again. Cancel works per group as for any workflow.

A destination counts as **reached** once its deploy groups have succeeded. The workflow records when its first deploy in
a production environment succeeds (`ReachedProductionAt`), with an event. The exit gate asks nothing yet: a check that
what was deployed is healthy belongs to the instance and its observations, and a bake time before the next stage, when
it is built, waits there.

### How a release stands is the server's to say

`release`, `releaseByName` and `releasesContainingArtifact` serve release workflows in the shape a release has, worked
out by the server from the groups: its outcome, the highest stage it deployed in, and the destination it waits at and
why. A release's groups, a stage per environment with its gates and a group per slot it deploys to, are read as the
workflow's, in its subject's Activity (ADR012). A client draws the result and decides nothing, so no client re-derives
a rule and drifts from the platform's.

How a release stands as a whole is the server's too: waiting on a person — for a destination's approvers, or on a plan
held for review — queued behind another release, in progress, **waiting** where it is due at a destination it cannot
enter yet (no slot built there, a freeze, a suspension), superseded, deployed wherever its path took it; and once it has
stopped, by how: **partly deployed** where it reached a destination before a later one failed or was rejected, so what
it ships is on part of its path only; **rejected** where somebody said no before anything was deployed, a decision
rather than a failure; **abandoned** where it was given up first; **failed** otherwise.

A release's header names what it ships — a component's **build** and its spec version, or a resource's spec version —
each linked to where it is read: the artifact's page, the version on its subject's.

### The Orchestrator passes its gates

An environment's gates are passed by `PassReleaseDestinations`, a trigger handled in the Orchestrator
([ADR007](./adr007-execution-and-synchronization.md)), acting as the platform principal. It reads every running release
of the subject, and of every subject with a destination waiting for it to be built, passes what may pass of each
reached entry gate, and reaches the deploy groups in the same save that found their environment free, so nothing else
takes their placements in between. An exit gate reached in that save passes in it too, and the environments after it
are reached there. It is sent for a subject when a
destination is reached, when the people it asks for have agreed, and when any attempt of work on the subject ends —
another release of it, an apply, a rollback, a teardown. It is sent for every release when a provision of an environment
ends, when a freeze is lifted, when a subject's releases are resumed and when a slot converges.

It is partitioned by the subject, so one subject's queue is decided one look at a time. Looks sent for every release run
in the partition of what freed them; two looks deciding at the same moment save under the workflows' and the group
executions' concurrency tokens, and the instance lease keeps two deploys off one placement. A look with nothing to pass
changes nothing, so duplicated and missed events are harmless.

### Temporal keeps what takes time

Conditions that wait on the clock or call out — release windows, a bake time before the next stage, an external
check, approval timeouts — belong in Temporal when they are built, as short workflows or delayed triggers reporting
back as events, and are stated as on-release policy rather than on the path. None is built yet; each is recorded in
[LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery).

---

## Consequences

### Positive

- **One source of truth.** The release workflow and its group executions are the state; nothing holds a second copy,
  and the stages are drawn from them.
- **No long-running Temporal workflow to version.** A release can wait days for a production approval, and changing how
  a destination is passed changes the next look, not a history in flight.
- **The graph stays data**, read when the release is made rather than interpreted by code frozen in a workflow.
- **Robust to missed and repeated events**, because every look reads every running release of the subject.
- **One shape for every release.** A component's and a resource's release are the same workflow with the same steps,
  and a page draws them the same way.
- **What was verified below is what reaches production.** A release's build and spec version are fixed when it is
  made, and a newer release supersedes a stale one waiting, so production gets the latest change, not an old one late.
- **People decide on what is in front of them**: approvers agree once per environment that a release may go, and each
  plan is reviewed when it exists.
- A frozen version keeps its graph; adding a region is proposed in each subject's next version, with an author and a
  diff.

### Negative

- **The flow is not one piece of code.** How a release moves is `PassReleaseDestinations`, the workflow graph and the
  events that send them.
- **No per-release timeline in Temporal's UI.** The Portal's release view is the only timeline.
- **Conditions that take time are not built**: release windows and bake times need a delayed trigger first
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery)).
- **A release cannot skip a stage**, so a hotfix walks the whole path
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery)).
- **One subject per release.** Components that must move together are released one by one
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery)).

### Rejected alternatives

- **A long-running workflow per release** — best at timers, worst at everything the release already is: stored
  state people act on, read by the Portal, walked by a planner.
- **A `Release` record that asks for work node by node** — two records of one release, joined back by environment,
  slot and time, and moved by a reconciliation of its own beside the workflows. One workflow laid out when the release
  is made is the whole release, and its groups are what the stages are drawn from.
- **A shared promotion-path aggregate** — cannot know a per-version set of environments and slots, and becomes a
  second statement of the intent, free to disagree.
- **Gates and triggers on the path's edges** — an approval gate beside on-release policies is two ways to say one
  thing, which can disagree, and a gate an author can leave off is no guardrail. The one gate with a rule of its own is
  the publish-time production rule.
- **A post-deployment approval** — a person agreeing after the fact that a deployment counts, held in flight while
  the destination's queue waits behind it.
- **Releasing an environment's version** — a path of its own slots walked with promotions, approvals and a queue meant
  for moving a version through other environments. An environment's version goes nowhere else, so a release would be
  a second, slower way to build it.
- **Placing at release time** — a placement made before its destination is entered would show the subject where the
  release has not been, and hold a slot nothing has agreed to yet.
- **A node per group of an environment's slots** — it puts the environment's own order on every spec version's path,
  asks policy again inside one environment, and makes a slot wait for every slot of the node before rather than for
  the slots it depends on.
- **Taking placements away after an environment, in a leaving group of its own** — the environments after it would be
  entered while the old placements were still going, and the environment's stage would have no single point at which
  it is done.

---

← [ADR014: Input Provenance](./adr014-input-provenance.md) · [Index](./README.md) · [ADR016: Portal Presentation Modules](./adr016-portal-presentation-modules.md) →
