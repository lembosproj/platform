---
id: adr-012
title: "ADR012: Workflows"
# prettier-ignore
description: Architecture Decision Record (ADR) for how the platform changes real infrastructure — workflows laid out when they are made, a group execution per group and attempt, the tool chosen by the blueprint version, tool-neutral halves with tool work routed by queue, one approval rule, a cancel that stops the tool, and what the module tools — Terraform and OpenTofu — and Helm each do inside that shape.
---

## Context

Everything the platform builds or rolls out — a component into a slot, a resource, an environment's landing
zone, a slot's cluster — is long-running work against somebody else's cloud, with a result a person may have
to agree to first. [ADR007](./adr007-execution-and-synchronization.md) settles that such work is a Temporal
workflow started through the trigger table; this record settles its shape.

Four forces:

- **The subject does not decide the tool.** A resource is often a chart (Redis, an operator's custom
  resource); a component is often a module (a function, a managed container service); a slot level is often
  a chart on a cluster its foundation built.
- **A plan is only worth approving if the approval stops the work.** A workflow that blocks on a human holds
  a process open for something it cannot influence.
- **Tools fail for reasons that recur.** Re-running a failed apply overwrites the transcript a reader
  needed.
- **Cancel has to stop the tool**, not relabel a record while the process keeps running.

---

## Decision

### Orchestrated work is a workflow, its steps fixed when it is made

A `Workflow` is one piece of orchestrated work of one type, about one subject. Every step group and step it will run
is laid out when it is made, so what the work will do is readable before it starts, and a step nothing applied to when
it was reached is marked inactive with why rather than left out.

**Its groups and its steps are graphs.** A group names the groups before it and a step the steps of its group before it;
each waits for nothing it does not name, and its type sets every dependency when it lays the work out. A group is
reached once the groups before it have all passed, and cancelled, with why, once one of them cannot; this is decided in
one place in the Orchestrator, never by whatever runs a group. A step reached and held by something outside the work —
an approval owed, its destination's queue, a freeze, a suspension — is **waiting**, and says on what, apart from a step
not reached yet. A retry is the next **attempt** of the same workflow, numbered within it as a building block's versions
are ([ADR004](./adr004-versioned-building-blocks.md)).

What one group did in one attempt is a `GroupExecution`, an aggregate of its own with an execution per step. Workers
report on groups running at once, and under one root they would contend on its concurrency token for every step; apart,
each group moves its own, and the workflow's moves only on people's acts and on an attempt ending. Every move is
idempotent by state, because the activities reporting run at least once. A finished step keeps a report in its step
type's shape — for a connection check, the answer its recording wrote on the subject; for an inspect, what its
reading counted and what its import did ([ADR018](./adr018-connection-checks-and-source-access.md)). A step whose work
arrives in parts reports how far it got while it runs.

**A step group is a type of its own for each job**, each holding its own fields and checking its own rules: a gate
holds the work until its turn, a release's destination gate holds it until the environment may be entered, a check is
one thing a connection check asks, an inspect is a reading of one level's source, a drain waits for a slot to empty,
and an instance step group works on one instance, with a type for each sort of work there (provision, release,
preview, teardown, drift check). They are stored in one table, told apart by their type, and read through a
`StepGroup` interface with a type for each ([ADR009](./adr009-api-surface-and-service-defaults.md)).

**A workflow is read as a page draws it.** What a workflow is called, who started it, what it plans to change, what it
waits on, its graph, and what the person reading may do are worked out by the Orchestrator and read with the workflow.
A page or a CLI draws them and decides none of them, so two of them never say different things about the same work.
The fields are listed in [Automation's structural model](../domain/automation/structural-model.md); the rules are:

- **The title** is said from the work ("Apply 1.4.0", "Drain eu-north", "Check github-ci"), with the version it
  builds or checks. A release's title follows [ADR015](./adr015-releases.md#components-and-resources-are-released).
- **The answer** of a check or a reading says how its subject stands. A check that ran and found its target
  unreachable has succeeded as work, so its status says nothing about the subject; a page shows the answer instead.
- **The changes** stay null until something planned, so work still planning never reads as changing nothing.
- **What the reader may do** is said per policy for an approval, and never offered to the person who asked for the
  work. The workflow says whether a retry, or giving it up, would be taken now.
- **A subject's Activity** lists its own work. An environment's leaves out the releases and teardowns of the
  components and resources in it: they change far more often than the environment does.
- **A check is read under its subject's read permission** as well as `automation:workflows:read`, because what a check
  found — who a credential signs in as, which hosts answered — is the subject's to show. To anyone else the workflow is
  null and its rows are not there.
- **A version's preview and the update that built it** are set side by side, level by level, so a reader sees whether
  the update planned what the preview showed.

### Workflows at instances: provision, release, teardown, preview and drift check

Work at **instances** is of six types, which share one layout (`InstanceWorkflow`): an instance step group per
instance. Where the work waits for its turn — a published environment version's provision — a gate leads them, and
every instance step group follows it. A release along a path has an entry gate per environment instead.

- A **`ReleaseWorkflow`** deploys what a release ships, whatever its subject: a component's or a resource's release
  along its path, a component's rollback, and the version in force redeployed at one placement.
- A **`ProvisionWorkflow`** is the provisioning that is no release: a published environment version's build, and what
  a teardown took brought back. Recreating a slot builds the foundation where what stands there is not what the
  version in force asks for, then the slot's level, which waits for the foundation. Rebuilding a torn-down environment
  does the same for every slot its teardown took (see below).
- A **`DraftVersionPreviewWorkflow`** plans what publishing a draft environment version would change, and changes
  nothing (see below).
- A **`TeardownWorkflow`** destroys what stands at an instance and ends it (see below).
- A **`DrainWorkflow`** empties a slot and, unless the slot is kept, tears it down (see below).
- A **`DriftCheckWorkflow`** asks the tool whether what stands at a component's or a resource's instance is still what
  it left there, and changes nothing (see below).

A release or a provision workflow applies a blueprint version at one or more instances; a preview only plans it.
An instance is a component's or resource's instance in a slot, an environment's foundation, or one of its slots. The
workflow belongs to the component, resource or environment whose page lists it.

Each instance has an **instance step group**, keyed `foundation` or `slot-` and the slot's name. When the workflow is
made, the group records the instance, its environment and slot, the tool, and the versions it was asked with. A release
step group also records the build it deploys, and a teardown step group the grace and snapshot its retention gives. A
component's build is deployed only by a release, so a provision step group never works on a component.

A foundation sits under every slot, so its group also names the slot whose targets and values it uses. A group may
also name the groups of its workflow it waits for: a slot's level waits for the foundation it stands on, whose outputs
it reads.

**An environment's level publishes to its slots.** When a foundation's or a slot's group reads what its level
published, three things are recorded with the deployment:

- the outputs reach the slots that read them as `environment.outputs.*`: the foundation's reach every slot not being
  torn down, and a slot's level reaches its own slot. They are merged onto what the slot has, because its values come
  from two levels;
- the foundation, and the slot, read as built for the version the group was pinned to. With no slot level, the
  foundation's build is the whole of a slot's;
- the execution targets the level generates are made ([ADR011](./adr011-execution-targets.md)).

The request records only that. Everything else is worked out when the group starts:

- **The request checks only what it can see.** It refuses a slot that has never been built, a resource that is not in
  the slot, and an instance where other work is running.
- **The first step works out the configuration.** `ResolveConfiguration` picks the target the tool runs against and
  what the tool works from. For a module that is its state, state address and providers; for a chart, its release and
  namespace. It also checks that the state would not move.
  - The later steps, the group's sessions and its state access all read this step's report.
  - If it cannot work the configuration out, the step fails and says why.
  - Input values are not kept in the report. The tool reads them when it needs them, so no secret ends up in a
    report.
- **Policy is a step.** `EvaluatePolicy` judges the instance at its checkpoints from the platform's own facts, never
  from anything the caller sends. It keeps each verdict in its report, with the approvals the verdicts ask for.
- **Reaching the group starts it.** When the group is reached, the worker starts its plan half under the id
  `{workflowId:N}-{attempt}-{groupKey}-plan`. A repeated start finds the one already running, and a retry's new attempt
  gets its own ([ADR007](./adr007-execution-and-synchronization.md)).
- **Access belongs to the group.** Target sessions and access to the state the platform keeps name the group's step.
  They are issued only while its attempt runs, and only for what its first step resolved.

**The instance lease.** At most one piece of work in Lembos acts on an instance at a time. An instance step group holds
its instance from when it is reached until it ends, through the wait for approval, so the plan a person approves is
still the plan when it is applied. The lease is a unique index over the group executions that hold an instance: two
groups reaching one instance at the same moment cannot both be saved. A person's request at an instance another holds is
refused. Work that only waits to build an instance holds nothing, so it refuses nobody: a group after another of its
workflow, a published version's provision waiting for its turn, or a release's deploy group whose destination is not
entered yet. That work waits instead when its turn comes, as a destination does.

**A draft version's preview** asks what publishing a draft would change in what is already built
(`previewDraftVersion`). It is a workflow type of its own, so no flag says that a group only plans: the type does. It
has a `PreviewStepGroup` for each built level whose build the draft changes:

- the foundation, where the draft's foundation signature differs from the one of the version that built what stands —
  the rule a published version's provision uses to pass over a standing foundation;
- each built slot whose slot signature differs, where the blueprint has a slot level.

Levels the draft leaves alone, slots never built and slots being emptied are left out, and a draft that changes nothing
built is refused: the impact analysis already says what it would add. One rule says which levels a preview plans
(`PreviewLevelResolver`), and the impact analysis reads it too, so the publish sheet offers a preview only where asking
for one would make it. Each group runs its tool's plan half (the table below), and its groups wait for nothing. It
changes nothing:

- its state access can read and lock, and never write;
- its `policy` step asks the on-plan and before-deploy rules and waits for nobody; a verdict that would block an apply is
  recorded on the step and does not fail the preview;
- a chart's `init` puts nothing right: a release left pending is said, and left for the next apply;
- it is never a build: the checks that wait for an environment or a dependency to be built pass it over, it is never
  the latest work at an instance, and it raises no webhook or notification.

A preview answers for the draft as it was when it was made, so it records the draft's content hash then. It is
**current** while the draft's content is the same and what it planned against still stands; an edit that changes
nothing a version declares, such as its notes, keeps it current. Asked for again, a preview of the draft as it is now
that plans or has planned answers the ask, so the publish sheet asks each time it opens and plans once; one that failed,
was cancelled or went stale is asked again.

**A preview goes stale** once the environment is applied, torn down or rebuilt after its latest attempt started to plan:
a deployment made at any of its levels, or one a teardown took away. Any level counts, not only the ones it planned,
since a slot taken away changes what the foundation's plan would find. The read side says since when and what changed
(`staleSince`, `staleReason`), and a stale preview is never current, so the publish sheet never shows it as the plan the
publish runs. The rule is worked out from the levels' deployments (`Instance.FirstChangeSince`) rather than recorded, so
nothing has to remember to mark a preview.

**While a preview plans, its draft is held.** A change to the draft, publishing it and discarding it are refused,
naming the preview, until it has planned or is cancelled (`cancelDraftVersionPreview`, which cancels every group that
has not ended). A preview that went on planning a draft that changed under it would answer for nothing, and a version
published meanwhile would be one nobody saw planned. It is held only while it plans: a preview is short, and its answer
is what the person is waiting to read.

**An apply** has no gate. A person's request — a recreation, a rebuild, a rollback, a teardown, a drain — is refused at
once where a rule of its `InstanceWorkflow.GatePhase` blocks the work at any of its instances: before-deploy for an
apply, decommission for a teardown. The rules are asked once for all its instances, and a refused request records
nothing. A published version's provision waits for its turn in a gate of one step instead (below). Each instance step
group's steps, each after the one before:

| Tool      | Plan half                                     | Apply half          |
|-----------|-----------------------------------------------|---------------------|
| Terraform | `resolve`, `init`, `plan`, `policy`           | `apply`, `outputs`  |
| Helm      | `resolve`, `init`, `render`, `diff`, `policy` | `upgrade`, `status` |

- **The `policy` step judges the plan and holds its approvals.** After the plan, it asks the on-plan and before-deploy
  rules that apply to the instance. Its report keeps each verdict and the approvals they ask for: owed, given, and a
  rejection. The Orchestrator decides how it ends:
  - a verdict that blocks fails the step, which keeps the verdicts;
  - where no policy applies, the step is inactive ("No policy applies here."), so it never reads as a check that
    passed; the same holds for a release's entry gate;
  - where the plan found no changes, the step passes and the change is skipped: there is nothing to agree to;
  - where the verdicts ask for nobody, the step passes;
  - otherwise it waits for the people each policy asks for, from that policy's scope, and passes once every policy
    has them ([ADR006](./adr006-three-layer-authorization.md)). The person who asked for the work never approves it.
    A person may reject the plan for any one policy: the step ends rejected, and the steps after it are cancelled.
- **The apply half starts when the policy step passes**, under the id `{workflowId:N}-{attempt}-{groupKey}-apply`.
  Nothing is held open while a person decides.
- **Only the approved plan is applied.** The plan and the diff report a fingerprint of every change they hold: each
  resource address with its actions, or the manifest difference. The apply plans again, and the Orchestrator starts it
  only when the new plan has the same fingerprint. If it differs, the step fails and says that something changed
  outside Lembos since the approval. Nothing in Lembos could have changed the instance, because the group held it. An
  apply interrupted mid-change goes on in its attempt while its new plan does only less of what was approved: each
  change it holds is one the approved plan named, with the same action, or the half of an approved replacement that is
  left, and neither list was cut short. The apply sends its plan's changes with the fingerprint for this. Any other
  plan fails the step, which says that its own earlier try was interrupted partway. A person's retry plans what is
  left and asks for approval again.
- **A resource the state lost is adopted, not made again.** An apply that finds its resource standing outside the
  state fails on it, and where the tool's error names the resource's ID (azurerm's "already exists - … needs to be
  imported into the State"), the failed row keeps it. A person's retry may adopt it: the next attempt's group imports
  it, as an `import` block in the root module the worker writes, so the plan lists it as an import, policy and
  approval see it, and the apply brings it under the state. Only the instance's own leftover is adopted: something
  earlier work at the same instance was making, in this workflow or another — an approved create that a worker
  interrupted, or a create that failed or was left unfinished. Anything else is refused, since adopting it would put
  under the instance, and so under its teardown, a resource something other than Lembos made.
- **Each resource left standing has one choice.** One rule (`Adoption.Choose`) gives every such resource one of three
  choices, and a retry refuses by the same rule, so a page never offers what the retry would refuse. **Adopt** where an interrupted try of this work was making it: it is the instance's own and works.
  **Retry or replace** where earlier work's create failed: the cloud may remove what it left on its own, so a plain
  retry comes first; a replace imports it and plans it with `-replace`, destroying and making it again, which the plan
  shows for approval. A teardown does not replace, since its plan only destroys. **Neither** where Lembos did not make
  it, with the reason: remove it at the cloud, or import it by hand. The choices are listed in
  [the one next step](#one-next-step-for-work-that-ended-short).
- **A plan names what it changes.** The plan step lists each resource it would create, update, delete, replace or
  import, and the diff step each object a chart would add, change or remove, by the name a reader finds it by in the
  cloud or the cluster. Reads and no-ops are left out, as Terraform's own summary leaves them, except an import, which
  Terraform plans as a no-op and a person agreed to. An import that also updates or replaces the resource is listed
  by that action, so approval sees the destroy a replacement makes. The list keeps no values, which can
  be secret: they stay in the transcript. It stops at 200 and says how many more there are, so a plan of thousands of
  resources does not make every read of its workflow as large.
- **An apply says what it did to each resource.** The step that changes the instance lists every resource or object
  the approved plan named, with how its change ended: done, failed, left unfinished, or not reached. It is recorded on a
  failure too, since that is when it matters most: a reader sees what stands before trying again. Helm does not report
  object by object, so a chart's objects read done where Helm finished and unfinished where it failed.
- **What stands is the instance's.** The last step reports what the instance published, and what its tool recorded
  standing once the work ended (`Standing`), with a sensitive value or a Secret's never kept. It runs where the change
  was skipped too, so every deployment says what it left; a state or a manifest that cannot be read fails nothing, and
  the step says so. The instance records the deployment, made by the group execution, with the outputs and the
  sensitive names.

**A published environment version is built by a provision.** An environment's version goes only into its own
environment, so it is provisioned there rather than released ([ADR015](./adr015-releases.md)). Publishing it makes a
`ProvisionWorkflow` of the environment through a trigger handled in the Orchestrator, as the person who published it,
so they never approve its plans. It is laid out from the slots as they are when it is made:

- **The foundation's group, then a group per slot** where the blueprint has a slot level. Each slot's group waits for
  the foundation and for the slots it depends on ([ADR005](./adr005-delivery-model.md)), so slots that depend on
  nothing build in parallel. A slot being emptied or torn down is left out.
- **Its gate only waits for its turn.** Its one step, `queue` (`AwaitQueue`), waits while a provision of the environment
  made before it is still waiting or running, and while other work holds a level it builds or waits to build it. Its
  reason names the work it waits for. So versions published in quick succession are built in the order they were
  published, and the last one published is what stands. While it waits it holds nothing, and its levels are not yet
  asked to be what the version says, so nothing reads as drifted early.
- **When its turn comes**, in one save: the foundation and the slots are asked to be what the version declares; a slot
  emptied or torn down since is passed over, marked inactive with why; the foundation is passed over as unchanged
  where it already stands as the version asks and slots stand on it, and its outputs reach the slots; and the first
  levels are reached, which takes them. Each level's `policy` step asks before-deploy policy of its own plan. With no slot
  level the foundation is the whole build, and is planned even when it stands, so a publish still checks the account;
  its plan finds no changes and its apply is skipped.
- **The queue is looked at** when a provision's gate is reached and whenever an attempt of any work on the environment
  ends, one look at a time per environment. A freeze does not hold it: a freeze holds releases, and this is none.

A person may cancel a provision waiting for its turn at its gate. A retry of one waits for its turn again rather than
being refused for busy levels, and is refused once a later version is in force, whose own provision builds that.

**A person stops a group** with a cancel ([Cancel stops the tool](#cancel-stops-the-tool)). An attempt ends failed,
rejected, cancelled, superseded or succeeded, from its groups. Superseded is a release's: a newer release took a
destination it waited at ([ADR015](./adr015-releases.md)).

**A rollback is named by a deployment.** A person returns a component's instance to an earlier deployment, named by what
made it. The choices are the instance's own: an earlier deployment that was replaced, not rolled back or taken away, and
ran a build. The read side says which deployments can be returned to. The rollback is a release workflow like any apply.
Its build is checked against quarantine when it is asked for, when its group starts and before it applies. Policy reads
`instance.is-rollback` from its release step group, and when it is applied, what stood ends as rolled back.

**The version in force is redeployed without a new version** (`redeployInstance`). It is a release workflow with one
release step group, which plans and applies the spec version in force at one placement, with the same build for a
component. It puts back what was changed outside Lembos, and makes again what was deleted or torn down. Publishing a
version that changes nothing did the same, but told every reader of the version list that something had changed.

- **Its plan meets policy and approval as any other.** An earlier approval never counts for it.
- **It works at one placement only.** Other environments are untouched, so it is no second way to release.
- **It never takes a version past its release path.** Where the version in force is newer than the one last released to
  the placement, the run is refused and says so: that version's release brings it, past the gates before it
  ([ADR015](./adr015-releases.md)). It is refused too where a person abandoned the latest release here before it
  deployed.
- **It is refused wherever a release could not deploy**: releases into the environment are frozen or suspended, the
  build is quarantined, the slot takes no work, the version no longer names the slot, or other work holds the placement.
- **Its retry is refused by the same rules**, and where the placement asks for another version or build by then.
- **It adopts what a drift check found outside the state**, where the person asks for it (`adopt`). Each resource is
  imported by the ID the check found, never by one the caller sends.

**A retry is the next attempt.** A person retries a workflow at instances once its latest attempt ended without
succeeding. The groups that passed are carried into the new attempt, their steps skipped with "Succeeded in attempt N",
so the groups after them read them as passed. A retry is refused where a rule of the workflow's `GatePhase` now blocks
the work, as a person's request is. A published version's provision is not refused but waits for its turn again, and a
release along a path is not refused either: its groups ask policy again as they run. Every other group runs again from
its first step: it plans, asks policy and waits for approval again on its new plan, and takes its instance again. A
retry is also refused while the attempt runs, after it succeeded, after a newer release superseded it, and while other
work holds an instance it would run again.

### One next step for work that ended short

A run that ended short, and a placement that is not as its version asks, have **one next step** (`nextStep`): what it
is, what it does, why, and whether people must approve it. The server works it out (`NextStepReader`), and the run's
page, the placement's page and an agent read the same answer. Each step is offered by the checks its command refuses
by, so nobody is offered a step that fails at the click. In the Portal it is a chip beside the status, which opens on the
reason, what the step does, and its buttons.

| Where                                                      | Next step                                                   |
|------------------------------------------------------------|-------------------------------------------------------------|
| The latest attempt failed, was rejected or was cancelled   | Retry, which keeps what passed                              |
| The same, and its apply found a resource outside the state | Adopt, or retry first and then replace                      |
| A teardown stopped                                         | Retry, which goes on with the teardown                      |
| Nothing was built, and that work cannot be retried         | Redeploy                                                    |
| The placement drifted                                      | Redeploy, which puts back what changed                      |
| Everything there was deleted outside Lembos                | Redeploy, which makes it again                              |
| The placement was torn down                                | Redeploy, where its version still names the slot            |
| A drift check found a resource the state lost              | Adopt, by redeploying the version with an import            |
| A step would be refused, or policy blocks the redeploy     | None, with the reason                                       |
| Other work has run there since                             | None, with the reason                                       |
| Work is open there, or it stands as Lembos left it         | No next step at all                                         |

A failed run is retried rather than redeployed, because a retry keeps what passed. Work that can still go on comes
before how the placement stands, so the two pages never name two steps. Whether people must approve is policy's answer
when the page is read. The plan is judged again when it is made, and a rule about the plan itself can still ask then.

### Teardowns and drift checks

**A teardown** destroys what stands at a component's or a resource's placement and ends it, asked for by a person
(`tearDownWorkloadInstance`, with a reason). The request is refused where a resource's retention protects it, where a
component standing beside a resource depends on it, where a snapshot is asked for that the blueprint cannot take
([ADR005](./adr005-delivery-model.md)), and where a decommission rule blocks it. The placement is being torn down from
the request. Its steps, each after the one before:

| Tool      | Grace    | Plan half                           | Destroy half                |
|-----------|----------|-------------------------------------|-----------------------------|
| Terraform | `grace`? | `resolve`, `init`, `plan`, `policy` | `destroy`, `decommission`   |
| Helm      | `grace`? | `resolve`, `init`, `diff`, `policy` | `uninstall`, `decommission` |

- **The grace comes first** where the retention of the spec version that placed it gives one, and something stands
  there (`WorkloadInstance.GraceBeforeDestroy`). A placement where no apply ever completed has no grace, and nor has
  one whose kept state records no resources: there is nothing to lose, and the wait would only hold back the teardown
  of its environment. Lembos counts the resources of each state it keeps as the state is written, without the data
  sources a module only reads. A state it cannot count, one kept in a target and a chart's release keep their grace. It
  waits from when the group is reached, so a retry waits it out again, unless the state is empty by then. The Orchestrator passes it with a trigger due at its end, and passing it
  starts the plan half; nothing runs and nothing is held open while it waits, and a cancel ends it at once.
- **A person may skip the grace** (`skipGrace`, with a reason), under the teardown's own permission and reach over the
  component or the resource. The step ends as skipped with the reason, the audit log keeps it, and skipping starts the
  plan half as passing does. Only a grace being waited out can be skipped. The destroy still asks decommission policy,
  so a policy that asks for approval still holds.
- **It destroys what stands.** `resolve` reports the target and the tool's state the placement was deployed with, not
  ones worked out again. The plan is a destroy plan, approved as an apply's plan is: its `policy` step asks the
  on-plan and before-teardown rules, and holds the approvals they ask for. The destroy half plans again and destroys
  only the plan that was approved.
- **No snapshot step.** A module takes its own snapshot inside its destroy when it is handed
  `retention.snapshotBeforeDestroy`, so no step claims the platform took one.
- **`decommission` is the Orchestrator's.** Once what stood is gone, or there was nothing left to destroy, it ends the
  deployment as decommissioned, terminates the placement and deletes the state the platform kept for it. State kept in
  an account of its own is that account's, and is left there. The worker asks for it after the destroy half's tool work,
  as an activity of its own retried like `resolve` and `policy`: a tool's activity is never retried, and a lost call
  there would end the group as succeeded while the placement still stood.
- **Cancelled or rejected before the destroy starts, the placement is kept**: nothing was taken away, so it stands
  again, and a retry is refused — taking it away is a new request. After the destroy started, it stays being torn down
  and a retry goes on. Its standing says the teardown stopped, with that run, and the placement offers **Tear down
  again**, a retry, beside Keep.
- **A placement torn down is placed again** by a rollout of a spec version that still names its slot: the same record,
  so its deployments read as one line. A cordoned or draining slot takes nothing new, so it is placed again only once
  the slot is schedulable.

**A drift check** asks whether what stands at a component's or a resource's placement is still what its tool left there
(`requestDriftCheck`, by whoever may start work there and reaches its subject; or `startDueDriftCheck`, by the drift
sweep). What counts as drift for each tool, and what a blueprint version leaves out, is
[ADR005](./adr005-delivery-model.md#desired-and-observed-on-both-layers)'s; this is how the check runs. It is a
`DriftCheckWorkflow` of the component or the resource, listed in its Activity, with one `DriftCheckStepGroup` that
holds the placement. It has no gate and no policy step, since nothing it does is judged. It is refused while other work
holds the placement, and where nothing stands. Its steps, each after the one before, are the same for both tools:

| Tool      | Steps                      |
|-----------|----------------------------|
| Terraform | `resolve`, `init`, `drift` |
| Helm      | `resolve`, `init`, `drift` |

- **It reads what stands.** `resolve` reports the target and the tool's state the placement was deployed with, as a
  teardown's does, and the values its module was applied with, so a value changed since is never read as drift.
- **`drift` (`CheckDrift`) is the tool's question**, and changes nothing: a refresh-only plan for a module, or a dry
  run of the release's own manifest for a chart (`init` reaches the cluster and fetches no chart). The plan is thrown
  away with the workspace, and the state is read and locked, never written, as a preview's. The report
  (`DriftReport`) is bounded as a plan's changes are, and keeps no sensitive value.
- **What the tool reports is what is found.** Lembos adds no rule of its own about which changes count, so a reader
  can match the report line by line with the log beside it.
- **A module's check also finds what the state lost.** Terraform cannot report a resource its state no longer records.
  The Orchestrator compares what the check read with the resources the standing deployment recorded, and reports each
  one missing as outside the state, with its ID ([ADR005](./adr005-delivery-model.md)).
- **What it found is kept on the placement** (`recordDrift`). Its answer is "No drift", or "Drifted" with how many
  resources or objects changed, are gone, are extra or are no longer in the state, drawn as drift and never as a failure, since the check did its
  work.
- **Its group publishes no webhook and tells nobody**, as a preview's: a check's success says nothing about whether it
  found drift. Like a preview, it is never the latest work at an instance, nor a failure among its owners' work. What
  it found does: drift found tells the placement's owners and raises `instance.drifted`, once for each finding, and
  drift put right raises `instance.drift-resolved` ([ADR019](./adr019-notifications.md),
  [ADR020](./adr020-webhooks-and-the-event-catalog.md)).
- **The drift sweep asks for it on a schedule.** A Temporal schedule (`drift-sweep`) on the Worker's own queue
  (`drift`), served as the Drift Reconciler, asks which live placements are due (`driftChecksDue`) and starts a check
  at each (`startDueDriftCheck`). The Orchestrator decides what is due, and starts nothing where a placement was
  checked or held since it was listed, so a call made again after a retry starts one check. The Drift Reconciler holds
  `internal:reconciliation:observe` and nothing that changes what is asked for; each check runs on its tool's queue as
  the Execution Agent, as a person's does.
- **Only what says something is kept.** A retention sweep (`drift-check-retention`), as the Execution Agent
  (`internal:retention:drift-checks`), asks which checks an instance no longer keeps (`driftChecksPastRetention`) and
  removes them (`forgetDriftChecks`), each workflow with its attempts, groups, steps and transcripts. The Orchestrator
  applies the rule again on removal and leaves anything it keeps. This is the only workflow the platform removes; its
  audit entries stay, so `removedWorkflow` can say a link leads to a check that was removed, and why.

The interval, how often the sweeps run and how many checks an instance keeps are in
[Configuring the platform](../platform-configuration.md#drift-checks).

**A drain** empties a slot (`drainSlot`, with an optional deadline and reason). It is a `DrainWorkflow` of the
environment, and from the request the slot is draining: nothing new lands there and nothing is rolled out to it.

- **A drain step group** (`drain-` and the slot's name) holds the slot instance from when it is reached, so no other
  work acts there while it waits. Its one step, `empty` (`AwaitEmpty`), waits while placements stand in the slot. Its
  report says how many still stand and the deadline. The Orchestrator looks when the group is reached and each time a
  placement leaves the slot, and passes the step once the last one has left. Nothing is removed for the owners of what
  stands there: they move it, or tear it down, from the slot's drain plan.
- **Then the slot is torn down**, by default. The slot level's `TeardownStepGroup` comes after the drain: empty, then
  destroy, as the graph draws them. The workflow has no gate. Decommission policy is asked when a person asks, so a
  drain it blocks is refused before the wait for the slot to empty starts, and the teardown's `policy` step asks it
  again of its destroy plan. Its `decommission` ends the slot: the slot reads as terminated, what its level built ends
  as decommissioned, and the targets it generated are removed. A slot with no level of its own has nothing to destroy,
  so its drain group ends it with a `decommission` step of its own.
- **A slot may be kept** once it is empty ("keep the slot"). The workflow then has only the drain group and ends when
  the slot is empty. The slot stays drained until somebody makes it schedulable again or drains it again to tear it
  down.
- **Drained again while its drain waits, only the deadline moves.** A slot a drain holds is not made schedulable
  under it: cancelling the drain is the way back. A draining slot is never cordoned.
- **The deadline is a notice, never a trigger.** Once it passes while placements still stand, each of them reads as
  overdue, and their owners are told. Nothing is removed.
- **A slot's teardown never takes the foundation**, even from the environment's last slot: that is a teardown of the
  environment, a different act with a different scope.

**An environment's teardown** (`tearDownEnvironment`, with a reason) is a `TeardownWorkflow` of the environment, with
no gate. It is refused at once where a decommission rule blocks it. Every slot drains as above, all in parallel, from
the request. Each slot's level is torn down once that slot is empty. The foundation's group comes after all of them,
and its `decommission` ends the foundation and removes what it generated. It waits for what stands rather than
refusing: every slot drains from the request, so nothing new lands while its owners move what is there.

**Cancelled or rejected before a destroy starts, a drained slot is schedulable again**, as a placement is kept:
nothing was taken away. The `decommission` step is the only place where a slot or the foundation ends; until then the
draining state keeps new work and rollouts away from it. **A teardown that completes clears its slots' drain**, and a
cordon with it: nothing lands on a slot that is gone, so a torn-down slot reads as torn down only, and its drain does
not stand in the way of building it again.

**A torn-down environment is built again by Rebuild** (`rebuildEnvironment`), a `ProvisionWorkflow` of the
environment made as a slot's recreation is, with no gate. It builds the foundation and every torn-down slot the version
in force declares, each slot after the foundation it stands on and after the slots it depends on. It does not ask per
slot, because no slot stands without its foundation. It is offered only while the foundation is torn down: a slot torn
down on its own, under a standing foundation, comes back with its own Recreate. It is refused where the environment is
archived or has no version in force, where that version declares none of the torn-down slots, and where other work is
building a level it would build. What it would bring back, and why it cannot run now, are one rule
(`EnvironmentRebuild`) that the command, the environment's `rebuild` field and the publish impact all read.

**Publishing over a torn-down environment builds nothing.** A destroyed slot is not quietly built again by a later
publish, because somebody destroyed it. The publish impact says so, and offers **Publish and rebuild**
(`publishEnvironmentDraft` with `rebuild`): in the same save as the publish, every torn-down slot the version declares is
asked to be built again, so the version's own provision lays out the foundation and those slots — one build, not a
second one racing it for the same levels. Rebuilding is said aloud, so the rule holds.

**A release is one release workflow**, laid out along the version's path an environment at a time, between an entry
and an exit gate whose steps the Orchestrator passes
([ADR015](./adr015-releases.md#a-release-is-one-workflow-laid-out-when-it-is-made)). A release step group has no
instance until its environment is entered; it is bound to the placement made then, and takes it when it is reached.

A published environment version, every release, rollbacks, a slot's recreation, an environment's rebuild, previews,
drift checks and every teardown make workflows: there is no other record of work at an instance.

**What a page reads of the work at an instance is the workflows'**, worked out by the server: what a deployment
published (a sensitive value by its name alone), an instance's latest work, where a build runs, and which instances
are failing. A failure followed by a success at the same instance is history, and a plan that changes nothing, or a
drift check, is no work there.

### The tool is chosen by the blueprint version

The tool of the level being built — the blueprint version's own (`Tool`), or for a slot level its slot tool (`SlotTool`)
— decides the tool type, the execution target type ([ADR011](./adr011-execution-targets.md)) and the queue. The subject
decides none of them. Every tool names its type, written onto it when it is made from its blueprint's declaration
(`Blueprint.ToolType`), so a published version never changes tool because its blueprint's declaration did. The tools are
Terraform and OpenTofu for a module, and Helm for a chart; a tool of an author's own, fetched and invoked by commands
they write, is not offered, because nothing in the execution plane could run it. A module moves between Terraform and
OpenTofu keeping what was read off it, its drift rules and where its state lives: both read the same module, state and
providers.

### Tool work routed by queue

An instance step group's plan half, its apply half and its cancel are tool-neutral Temporal workflows on `execution`
(`InstanceStepGroupPlanWorkflow`, `InstanceStepGroupApplyWorkflow`, `InstanceStepGroupCancelWorkflow`), under the ids
above. Only the tool's work is sent to the queue of the fleet that has the tool: `execution-modules` for a module,
whichever tool applies it, and `execution-helm` for a chart. So the trigger starts a group without knowing which tool
its blueprint uses, and a fleet carries only the binaries it runs. The module fleet fetches the binary the work names,
`terraform` or `tofu`, and both share its provider cache. A check and an inspect are each one Temporal workflow per
attempt ([ADR018](./adr018-connection-checks-and-source-access.md)).

### A family per tool, at every stage

What varies with the tool is a record per tool at each stage — what the group works from (its first step's
`ToolContext`), what the fleet is sent (`ToolWorkContext`), how it is prepared and how it is carried out — so a tool
added is a variant in each. The two module tools share one record at each stage, and a guard test holds that every
tool has one.

- **The context is worked out once, by the group's first step**, and never again: the plan half and the apply half an
  approval releases days later work from the same state at the same address and the same accounts, or the same release
  in the same namespace, whatever moved or was renamed between them. A teardown takes the context of the deployment it
  undoes.
- **Preparation reads once, then hands over.** Beside the executor, in one activity, it reads what the group was laid
  out with and its first step's report, its slot, its target, its module or chart and its values, because the parts
  constrain each other. The preparer for the group's tool then makes what that tool works from. It crosses Temporal as
  JSON with a discriminator per tool.

What the tool is called with is the Orchestrator's answer, not the worker's: preparing reads the group's resolved
inputs (`instanceInputs`, [ADR014](./adr014-input-provenance.md)). The group's first step works them out once, beside
its target and tool context (`ResolveConfigurationReport.Inputs`), so both halves call the module with the same values
and the deployment the group makes records what it was applied with (`Deployment.InputsJson`).

### The approval boundary ends a half rather than blocking it

A group whose plan needs approval ends its plan half once its `policy` step is asked, leaving that step waiting, and its
transcript recorded. The policy step passing starts the apply half through the trigger table, for a group that was
reached: a group marked inactive whole before it was reached starts nothing. Nothing is held open for a decision.

**One approval rule, and it is policy's.** A `policy` step waits when a policy that applies asks for approvals
([ADR006](./adr006-three-layer-authorization.md)): its on-plan verdicts and its before-deploy or before-teardown verdicts,
asked of the same plan. It owes one requirement per policy that asks for people, and passes only once each has that many
distinct people from the policy's scope, holding `automation:workflows:approve`, who agreed to it. Nothing is held
because of its stage except by a policy saying so — the built-in guards hold production applies, production teardowns
and resource teardowns. A destination's approval ([ADR015](./adr015-releases.md)) counts for nothing here: it agreed the
release may go before any plan existed, and each group owes its policies' approvals on the plan it then makes. The
person who asked for the work can never approve it. A step that asks nobody passes, and the apply half starts once the
plan is made.

**Approvals are given on the plan they agree to.** Before-deploy and before-teardown rules are asked beside plan time, by each
group's `policy` step, rather than once at a gate before any plan exists. So a person agrees to a plan they can read,
and one step shows the rules it asked, what they said and who agreed.

**Policy is judged when the work is asked for and at planning, for every group.** What a before-deploy or decommission
rule would block refuses a person's request before the workflow is made, and nothing is recorded. The `policy` step
judges each plan again on the server and records the verdicts and the approvals owed; the caller supplies no verdicts.
A warn-mode violation asks for one approval unless its policy asks for more. An enforcing violation, or a policy that
could not be decided, fails the step, and nothing after it runs. The worker reads no verdict: the Orchestrator starts
the apply half only when the policy step passes.

### Tool invocations do not retry; reads and writes do

Control-plane reads and writes retry. The tool does not: a failed apply failed for a reason that will recur,
and running it again spends the evidence. Retrying is a decision with a button behind it. Timeouts are long,
because a cluster takes minutes to appear.

A write that lost a race is sent again, as one a dropped connection lost is. A person cancelling a group, or abandoning
its release, changes the group as a step of it ends, and the Orchestrator answers that somebody changed it first
(`PRECONDITION_FAILED`). Every write is idempotent by state, so sending it again is safe. A refusal is not sent again:
the Orchestrator saying no says it the second time too.

**A worker going away is not the tool failing.** A worker shutting down interrupts its tool as a cancel does —
`SIGINT`, and the grace period to write state and release the lock, which the host's shutdown timeout and the
pod's termination grace both allow — and the activity reports the step **interrupted**, not failed. So does the
SDK when the shutdown window closes first, and a missed heartbeat, which is all a worker killed outright leaves.
The half takes interrupted work up again on the next worker, up to three tries in all: the same tool work, planning
again from whatever state the interrupted try kept. An activity reports the interruption only once its tool has
stopped, so then the next try waits only for the next worker, half a minute. A missed heartbeat or a closed shutdown
window says nothing of the tool, so then the next try waits out that grace, six minutes, by which the tool has stopped.
The step goes back to waiting meanwhile, with what it had printed, a note that it will be tried again, and when the
next try is due, rather than cancelled, which nobody did. The worker that reports the interruption sends that time, since
the wait is the worker's; the run counts down to it. A missed heartbeat on a worker that is still running — a node
that stalled — reaches the activity as a timeout of its token, and the step says interrupted then too, with the six
minutes: only a person's cancel ends a step as cancelled. An attempt whose group ended cancelled though nobody asked
reads **failed**, never succeeded, so it can be retried. Its next try's output is counted under the group's interruptions
([ADR013](./adr013-observability.md)). An apply interrupted mid-change goes on only while its new plan does no more
than what is left of the approved one (above). A lock still held at the next try is the killed case, and is reported for a person as below.

**A workflow going away is not work in progress.** A worker dying is noticed by its heartbeat; a workflow that is
simply gone — terminated from the Temporal UI, lost with a namespace, closed without reporting — is noticed by
nothing. Its group would read as running for ever, and hold its instance. So the Worker runs a **liveness sweep** on a
schedule:

- It asks the Orchestrator for every group execution of a group the worker runs — a check, an inspect, a provision, a
  release or a teardown — that has a step running and that nothing has written to for a threshold.
- It asks Temporal about each workflow that may run it: the plan, apply and cancel halves of an instance step group, or
  the one workflow of a check's or an inspect's attempt. A group any of them still runs is left alone, however quiet.
- One whose workflows have all closed or gone is settled. A running step fails with "its workflow ended without
  reporting" as the reason, keeping what it printed, so what it changed reads as drift; a step never reached is
  inactive. Where a person had asked it to stop, it ends **cancelled** instead. Retry takes a failed group up again.
- A group with no step running owes no workflow yet — the trigger table starts it, and that lag has an alert of its
  own — so it is never listed.

The record stays the Orchestrator's: the sweep hands back the concurrency token it found the group with, and a group
written meanwhile is refused rather than settled. The threshold and the interval are the Worker's
(`Workflows:Liveness`), minutes rather than seconds, because the cost of asking is a describe per workflow per quiet
group and the cost of waiting is a page that says running a little longer.

### Cancel stops the tool

A cancel of a group where a step runs is carried by the trigger table to `InstanceStepGroupCancelWorkflow`, which
cancels the group's halves and waits for them to close. A group **at rest** — a plan waiting for a person — ends
cancelled at once. Otherwise the record cannot tell whether a tool is mid-apply, so the executor interrupts the tool
gracefully (`SIGINT`, then `SIGKILL` only after a configured grace period, default five minutes), keeps the transcript,
and ends the step cancelled — or failed if the tool had to be killed. A cancelled apply records nothing as built, so
what it partly did reads as drift.

The next pass's init step **recovers** what an interrupted one left: Helm rolls back a `pending-*` release
or uninstalls a failed first install; Terraform reports a held lock, with its holder, for a person to release — on the
slot's state for state Lembos keeps, an audited act behind `delivery:states:unlock`, and with `force-unlock` in the
backend otherwise.

### Credentials become files, never arguments

Session material from the broker is written into the work's own directory as a `0600` file, deleted and rebuilt per
pass, and read by the tool from that file ([ADR011](./adr011-execution-targets.md)). Nothing reaches an argument list,
which is visible in a process listing. A session is issued per distinct target, and each provider block and the backend
name their own file, so no key sits in the tool's environment for a block to fall back on. None reaches a `.tf` file,
`terraform.tfvars.json` or a `TF_VAR_*` variable that a saved plan would carry.

### Terraform and OpenTofu

What follows holds for both module tools: they take the same commands, flags and `TF_*` variables, and read the same
modules, backends and state. Where they differ is the binary, how a release is checked, and which files a module is
read from — Terraform's `*.tf`, and OpenTofu's `*.tf` and `*.tofu`, where `x.tofu` takes the place of `x.tf`.

- **The worker writes the root module.** A published module declares no provider and no backend; the
  worker renders the provider, backend, module call, variables and outputs for each half. Emulator endpoints are
  emitted here, so a module never knows whether it runs against an emulator or a real account.
- **A block per provider configuration the group's first step recorded.** Which providers are configured from which
  target type is [ADR011](./adr011-execution-targets.md#a-module-says-which-providers-it-needs)'s. The module is handed
  each block by name, since naming any cancels the inheritance of the rest. A module whose providers were never read
  is given its target's account. A provider the module configures itself is handed nothing: Terraform will not
  override it. A module reaching no target is handed nothing and opens no session.
- **A group keeps its state at an address the Orchestrator gives it**: one per subject in its slot — an environment's
  foundation once for the environment — made of ids (`StateAddressResolver`), recorded in its first step's report.
  Every backend keeps a subject's state under it, so the platform's store and a bucket name it alike.
- **Lembos keeps state by default**, over the `http` backend built into Terraform and OpenTofu alike: `backend "http"
  {}`, with where and the access in `TF_HTTP_*`, which both read — the environment, because a saved plan keeps what
  `-backend-config` gave the backend. The Orchestrator serves GET, POST, LOCK and UNLOCK at `/state/{address}` on its
  internal listener; DELETE is refused, since state goes with its subject's teardown.
  - A `StateFile` per address holds every version written — serial, lineage, size, digest, object, and the group
    execution that wrote it — keeping the last twenty, and the lock a group execution holds. A write needs the held
    lock's id and is refused for another lineage or an older serial, the tools' own rule kept where the state is. The
    read side names the work holding a lock (`holder`) and serves an instance's own state (`keptState`).
  - Each version's bytes are an immutable object in the store transcripts are kept in, encrypted under a Data
    Protection purpose of its own ([ADR013](./adr013-observability.md)).
  - The access is a time-limited Data Protection token bound to the group execution, the address, and whether it may
    write, issued per activity as a session is (`issueStateAccess`, `internal:execution:state`). It is refused for
    another address and a group that has ended, and a group that may only plan reads and locks but never writes.
- **State kept in a target lives in the destination account**, in the store its tool names
  ([ADR011](./adr011-execution-targets.md#a-tool-says-where-its-state-lives-and-what-it-runs-under)). A bucket or a
  storage account the store needs is made directly and idempotently, in the account being provisioned, by the run.
- **The toolchain is fetched at the version the blueprint pins**, from the official distribution, and cached
  across tool work under a configured directory. Nothing fetched is run unverified: a Terraform archive has to hash
  to what HashiCorp's signed checksum file says, and an OpenTofu archive, from its GitHub release, to what OpenTofu's
  does — each checked against its publisher's release key, which the Worker carries — and a Helm archive to the
  checksum published beside it.
- **Providers come from one cache all tool work on a worker shares, and `init` only ever adds to it.** `init` takes
  the cache's exclusive gate, never asks for `-upgrade`, and links a provider the cache already holds
  (`TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE`): a workspace starts with no lock file, and by default
  Terraform then fetches the provider again and writes it over the cached copy — in place, under any tool work
  executing it, whose apply fails its handshake. The lock file this leaves is valid for the worker's platform only, and
  it is thrown away with the workspace. A workspace belongs to one Worker process.
- **The artifact is fetched at its pinned reference by the platform**, and a digest mismatch is a refusal.
- **A plan that finds no changes skips its apply.** Its `policy` step passes and asks nobody, because there is nothing
  to agree to. The steps say so themselves: the apply reads as skipped, with the reason, so every client tells the
  same story without working it out.

### Helm

- **A rendered manifest difference replaces the plan.** Helm has no plan, so the `diff` step compares
  `helm get manifest` (what the cluster holds) with `helm template` (what this group would install), line by
  line. A structural diff would need a scheme that knows server defaults; noise is what makes a reviewer stop
  reading.
- **A rollout says why it cannot start.** Helm prints nothing while `--wait` waits, so while the upgrade runs the
  worker writes each new warning the cluster raises about the release's own workloads into the step's log, once. It
  only informs; a cluster whose events cannot be read leaves the log as Helm leaves it.
- **A difference of nothing skips the upgrade**, as a terraform plan with no changes skips its apply: the policy step
  passes and asks nobody, the upgrade reads as skipped with the reason, and `helm status` still says what is running.
  Objects changed in the cluster behind the release's back are drift, found by a drift check
  ([ADR005](./adr005-delivery-model.md)) and put right when a person redeploys the version — not by a release with
  nothing of its own to install, as a side effect nobody approved.
- **A redeploy counts drift as a change.** Its two manifests are the same, so the `diff` step also asks the
  cluster, as a drift check does, and adds each object changed or deleted outside Lembos to what it would change
  (`DriftPutBack`). The fingerprint names those objects and fields, so other drift by the time of the apply asks for
  approval again. An object the release does not install is left alone.
- **The Orchestrator names the release, in the group's first step.** A component or resource release is named after
  it, in its target's namespace (or the slot's); a foundation after the environment; a slot level after
  `{environment}-{slot}`. The step records it (`HelmContext`), a chart's outputs read it as `release.*`, and the worker
  installs what it is told.
- **The status step runs the chart's tests, then reads what it installed.** Where the release's hooks hold a test
  (`helm.sh/hook: test`), `helm test` runs and is waited for, each test pod's log in the step's log, and a failing test
  fails the step; the release stays installed, as Helm leaves it. A chart with no tests is not tested. Then each object
  the level's extract outputs name ([ADR014](./adr014-input-provenance.md)) is read once, and its field walked: the
  step never waits for a value, so a chart that needs one present says so in a test. An absent value is left out and
  named in the log, and the deployment still succeeds.
- **A destroy uninstalls.** Its difference is the installed manifest against nothing, and a release that is
  not there completes with nothing to apply.
- **Charts are fetched for each half**; there is no shared cache to corrupt.
- **The Worker stamps the instance's marks on what a chart renders** ([ADR005](./adr005-delivery-model.md)): the labels
  `lembos.dev/instance` and `lembos.dev/instance-type` on each object's own metadata, never a selector or a pod
  template. The Worker's own executable is Helm's post-renderer, on every render and install, so the diff compares two
  renders marked alike and what the release records (`helm get manifest`) is what the cluster holds. Its image has no
  shell to run a script, so it is started directly by Helm 3 and through a plugin by Helm 4. A failure fails the Helm
  command, since an object installed unmarked is one nothing finds. A module's resources carry the same marks through
  the provider blocks the Worker writes into its root module (ADR005, ADR011).
- **One way of applying, whichever Helm a blueprint pins.** Helm 4 applies server-side by default, and an upgrade
  over a field another manager owns — a replica count an autoscaler set — then fails, its rollback with it, leaving
  the release failed for every later rollout and for recovery. The worker has Helm 4 apply client-side
  (`--server-side=false`, on upgrade and rollback), which is what Helm 3 does: the chart's value is merged back over
  the other manager's, and a blueprint moving between the two changes nothing about how its objects are applied.
  Server-side apply, and the field ownership it would bring, is not adopted.
- **Outputs are declared, not produced.** Helm has none of its own, so a chart's blueprint version maps each
  output it declares to what its group knows — its resolved values, its release, its context, or a field of an object
  it installed — checked at publish ([ADR014](./adr014-input-provenance.md)) and resolved by the Orchestrator when the
  group reads its outputs. A sensitive output is a reference to a secret, never a value. A chart can therefore be a
  foundation or a slot level, and a Helm resource can be depended on.

### Capacity is the worker's own

Tool work is a tool process plus what it links, against somebody else's API, and its cost is a property of the
pod it lands on. The Worker therefore decides for itself how many it takes, and a Kubernetes installation
grows the fleet from what that decision leaves waiting.

- **Admission happens at the queue, not inside an activity.** The workers for the two execution queues take
  a Temporal tuner whose activity slots come from one shared `ToolSlotSupplier`, so the ceiling is the pod's
  rather than each tool's. Temporal reserves a slot before it polls, so tool work the pod will not take stays on
  the task queue as backlog instead of holding a slot while it waits — which is also what a fleet can scale
  on. Every activity on these queues is tool work; a connection check is answered on its fleet's check queue instead,
  so it never waits for one ([ADR018](./adr018-connection-checks-and-source-access.md)).
- **Tool work counts against the ceiling; polls do not.** Each queue keeps one poll open while the pod is under its
  ceiling. If a poll counted as tool work, an idle queue's long poll would hold a slot and keep the other queue's
  work waiting. The cost is that the pod can run one task over its ceiling when both polls bring back a task at once.
- **The count is a ceiling; the container decides beneath it.** `Tools:Workspace:MaxConcurrentSteps` is the most
  tool work a pod runs. Under it, `Tools:Capacity` opens a poll only while the container's CPU and memory are under
  their targets, as fractions of its cgroup quota and limit, and the workspace volume has room for one more. A ramp
  delay follows each start, because work started a moment ago has not shown its cost yet. The first is admitted on
  the disk check alone, so a host that is busy for other reasons never starves the worker entirely. Where there is no
  cgroup — a developer's machine — the process's own figures stand in.
- **The caches are bounded by age.** A provider or a tool binary that no tool work has used for
  `Tools:Workspace:CacheRetention` is evicted. Use is recorded by touching the entry, and eviction takes the same
  exclusive gate `init` takes.
- **The fleet scales on backlog.** The Helm chart can scale the Worker on each execution queue's backlog (KEDA), or on
  CPU where KEDA is not installed.

### The halves are the same for every tool

A group has a plan half and an apply half because of the decision between them, not because of the tool, so the
halves are the same for every tool; only the steps inside them are the tool's (the tables above).

---

## Consequences

### Positive

- Any subject runs on any supported tool, with the choice written once, on the blueprint version.
- Cancel, recover, approval and the worker-facing mutations exist once.
- A new tool is an executor and a queue, not a new aggregate, workflow pair and API surface.
- A person approves the tool's own plan, and only that plan is applied. No process is held open while they decide.
- A group can always name the tool version, blueprint version and target it used.
- A failed apply keeps its transcript, because the platform never runs the tool again by itself. A worker that goes
  away is not a failure: its work goes on from another worker.
- A credential's lifetime is the step's lifetime, and it never appears in a process listing.
- Module state needs no bucket or backend to set up: Lembos keeps it, with the tools' own lock and lineage rules.
- A pod's concurrency follows its own resource limits rather than a number copied from another installation,
  and a fleet grows from the work its pods hold back.
- A torn-down environment comes back with one act, and a publish over it says it builds nothing rather than leaving
  the reader to find out. A placement that never stood is torn down at once, and a grace that protects nothing can be
  skipped, with the reason kept.
- A placement is put right with one act that makes no version, and a page, a script and an agent name the same act.
- A preview never stands in for the plan a publish runs once what it planned against has changed.

### Negative

- **The workflow and the tool run on different queues**, so a fleet missing a tool's module leaves groups
  waiting rather than refused.
- **Cancel is cooperative.** A tool that ignores `SIGINT` beyond the grace period, or a worker that dies
  mid-apply, still leaves a lock or a pending release, and releasing a Terraform lock stays a person's act.
- **A lost workflow is noticed by a sweep, not at once.** Its group reads as running for some minutes, and what the
  vanished apply did to the instance is known only as drift.
- **The Helm difference is textual**, so a reordering or re-rendered annotation reads as a change.
- **A rollout puts back what the chart renders**, a replica count an autoscaler set included, so a chart under an
  autoscaler leaves `replicas` out.
- **A changed field of a custom resource is not put back by redeploying a chart.** Helm patches a custom resource only
  by what differs between two manifests, and the two are the same. The run ends as succeeded, and the next drift check
  finds the change again. A custom resource that was deleted is made again.
- **A lost resource is adopted by its `id` attribute**, which is the import ID of most resource types and not of all.
  Where it is not, the plan fails and nothing is changed; the resource is then imported by hand.
- **Two toolchains** — two upgrade paths and two sets of version skew on the worker. A pinned version is also a one-way
  door: state written by a newer version cannot be read by an older one. [Compatibility](../compatibility.md) lists
  the releases a weekly workflow tests.
- **The Terraform root module is generated**, so a failed apply is debugged from a file the worker wrote.
- **State bootstrap is untracked infrastructure**, removed by hand.
- **State Lembos keeps is one more thing the platform must keep.** Losing the Orchestrator's store or its key ring
  loses the record of what every such module built; it is backed up with transcripts, and the versions kept are the
  only undo.
- **Terraform reaches the Orchestrator directly**, so a deployment's internal TLS has to be one the tool trusts.
- **A session exists on disk for the length of a step**, readable by another process on that host.
- **Admission measures the container, not the work.** Tool work that grows after it was admitted can take the pod
  past its targets; the ceiling bounds how far.
- **A skipped grace is gone.** Once skipped, the time to cancel a teardown asked for by mistake is the plan and its
  approval alone; only decommission policy, where it asks for approval, still stands between the request and the
  destroy.
- **A preview goes stale on any change to what stands**, even one that leaves its own plan unchanged, so a publish
  sheet sometimes plans again when the old answer would have done.

### Rejected alternatives

- **A record of work per subject type** — they converge on the same field list twice.
- **A record of work per tool** — puts an execution detail in front of every reader, and moves a subject's
  history when its blueprint changes tool.
- **Halves per subject and tool** — repeat everything that should be shared.
- **A workflow that waits for approval** — one open process per unreviewed plan.
- **Approval as a step of its own, after a gate that asks policy once** — the rules and the people they ask for were on
  different steps, and a gate's rules asked for approvals that each plan then gave, so the gate read as an approval
  that went missing.
- **Cancel by terminating the workflow** — leaves the tool running unrecorded, then kills it hard and loses
  the transcript.
- **State in Postgres large objects or a bytea column** — megabytes per version in the database every request reads,
  and backed up with it; the store transcripts use already holds large, immutable, encrypted bytes.
- **The access on `-backend-config`** — a saved plan keeps it, and a plan outlives the step its access was issued for.
- **Rebuild on every publish** — simplest for the person publishing, but it would quietly build again a slot somebody
  destroyed. Publish and rebuild keeps that rule and offers the rebuild aloud.
- **An unchanged new version, only to deploy again** — it fills a spec's history with versions that change nothing.
- **A redeploy that takes the newest version along** — one click would pass the gates of every environment before this one.
- **A stale flag written on the preview** — every build and teardown would have to remember to set it; worked out from
  what stands, it cannot be forgotten.

---

← [ADR011: Execution Targets](./adr011-execution-targets.md) · [Index](./README.md) · [ADR013: Observability](./adr013-observability.md) →
