# Automation — Structural Model

## Workflows

```mermaid
classDiagram
    class Workflow {
        <<abstract>>
    }
    class InstanceWorkflow {
        <<abstract>>
    }
    class InspectWorkflow {
        <<abstract>>
    }
    class StepGroup {
        <<abstract>>
    }
    class InstanceStepGroup {
        <<abstract>>
    }
    Workflow <|-- CheckConnectionWorkflow
    Workflow <|-- InspectWorkflow
    InspectWorkflow <|-- InspectModuleWorkflow
    InspectWorkflow <|-- InspectChartWorkflow
    Workflow <|-- InstanceWorkflow
    InstanceWorkflow <|-- ProvisionWorkflow
    InstanceWorkflow <|-- ReleaseWorkflow
    InstanceWorkflow <|-- TeardownWorkflow
    InstanceWorkflow <|-- DrainWorkflow
    InstanceWorkflow <|-- DraftVersionPreviewWorkflow
    InstanceWorkflow <|-- DriftCheckWorkflow
    StepGroup <|-- GateStepGroup
    StepGroup <|-- CheckStepGroup
    StepGroup <|-- InspectStepGroup
    StepGroup <|-- InstanceStepGroup
    InstanceStepGroup <|-- ProvisionStepGroup
    InstanceStepGroup <|-- ReleaseStepGroup
    InstanceStepGroup <|-- TeardownStepGroup
    InstanceStepGroup <|-- PreviewStepGroup
    InstanceStepGroup <|-- DriftCheckStepGroup
    StepGroup <|-- DrainStepGroup
    StepGroup <|-- DestinationStepGroup
    Workflow "1" *-- "1..*" StepGroup
    StepGroup "1" *-- "1..*" Step
    Workflow "1" *-- "1..*" Attempt
    GroupExecution "1" *-- "1..*" StepExecution
    GroupExecution ..> Workflow : WorkflowId, Attempt, GroupKey
```

### A workflow is its definition and its attempts

`Workflow` is abstract, with a class per `WorkflowType`, made by that type's factory and stored in one table by
`Type` ([ADR003](../../architecture-decisions/adr003-domain-modeling.md)). It holds what the work is about (`Subject`),
its step groups and their steps, and its attempts. It builds on `VersionedEntity`
([ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md)): an attempt is numbered within its
workflow and the latest is the one with the highest number, as a building block's versions are — and nothing of a
building block's lifecycle applies, since nothing pins an attempt.

A workflow is not owned. It is a record of an act rather than a thing a group possesses, so reach is checked against
what it is about.

### What a group did is an aggregate of its own

`GroupExecution` is keyed by workflow, attempt and group, and holds an execution per step of its group. It is a root
with its own concurrency token: the worker writes only these, so groups running at once never contend on one row, and
the workflow's token moves only on people's acts and on an attempt ending. It carries its workflow's subject too, so a
page following the subject hears every step move.

### The groups and the steps are graphs

A step group names the groups before it (`DependsOn`), and a step names the steps of its group before it. Each waits
for nothing it does not name, and follows only what is laid out before it, so both graphs are acyclic and read top to
bottom. `WorkflowGraph` walks this, and nothing else decides what runs next:

- A group with none before it is reached when its execution is made.
- Any other group is reached (`ReachedAt`) once every group before it has passed — succeeded, or inactive with nothing
  in it applying. It is cancelled, with why, once one of them cannot pass.
- Within a reached group, a step does its work only once every step it names has passed (succeeded, skipped or
  inactive). Ending a step without its work — failed, skipped, inactive, cancelled — waits for nothing.

A step execution is `Pending` until reached, and `Waiting` when reached and held by something outside the workflow — an
approval owed, its destination's queue, a place another holds, a freeze, a suspension — with what in its reason. Then
it is `Running`, and ends `Succeeded`, `Failed`, `Skipped`, `Inactive`, `Rejected`, `Cancelled` or `Superseded` (a
newer release took the destination it waited for). Every ending but success says why.

A group's status is worked out from its steps: failed once any failed, rejected once one was rejected, pending while
none has started, waiting while one is held and none runs, and running until all have ended. Once all have ended, it
is superseded or cancelled where a step was, inactive when nothing in it applied, and succeeded otherwise.

### A report has its step type's shape

`StepReport` is a polymorphic value with a record per `WorkflowStepType`, so each step type reports in its own shape:
a check's verification answer, a plan's or a diff's counts and fingerprint, an apply's outcome per resource, what a
queue or a destination waits on.

**A policy step's approvals are kept policy by policy** (ADR006). `EvaluatePolicyReport.Asks` is one
`ApprovalRequirement` per policy that asks for people, taking the largest count where one policy gave several
verdicts. `Checks` is the verdicts that check the work, leaving out a policy whose rule passed and that only asks for
people. `PolicyApprovals` holds the requirements, each agreement and a rejection, which names the policy it was for.
The approvals are met once every policy's row is (`Owed`). `WaitingOn` says what is still owed in a sentence:
"Waiting for 1 approver for lembos/production-release-guard."

### A connection check

`CheckConnectionWorkflow` is laid out from its subject when it is made: a target's one group, a credential's issuer and
each use, a blueprint version's proposed source while one waits and its artifacts. Its group and step keys are what the
worker reads to know what each asks ([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).

### An inspect

`InspectWorkflow` reads a draft level's source onto its `SourceInterface`, its subject: `InspectModuleWorkflow` for a
Terraform level, `InspectChartWorkflow` for a chart's. It holds the version and level it reads, so the worker reads
them without its subject, and the import it carries (`InspectImport`), copied from the subject's ask when it was made.
Its one group, `read`, has four steps: `fetch`, `read`, `record` and `import`, the last Inactive from the start where
no import was asked ([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).

### A step group is a class per type

`StepGroup` is abstract, with a class per `StepGroupType`, each holding its own fields and checking its own rules, and
stored in one table by `Type` with a column of its own for each type's field
([ADR003](../../architecture-decisions/adr003-domain-modeling.md)). A group is made before its workflow and joins it as
the workflow is laid out (`Attach`), which gives it its place among its siblings.

### Work at instances: a provision, a release, a teardown, a drain, a preview or a drift check

`InstanceWorkflow` works at one or more instances — a component's or resource's instance in a slot, an environment's
foundation, or one of its slots. An apply, a rollback, a teardown or a drain a person asks for is refused at once where
a rule of its `GatePhase` — before-deploy, or before-teardown for a teardown or a drain — blocks the work at any of them. How
each type is laid out is ADR012's (§"Workflows at instances: provision, release, teardown, preview and drift check").
It has six types:

- **`ProvisionWorkflow`** builds an environment's levels: a published version's build (`ForVersion`), or a torn-down
  slot brought back. Its groups are `ProvisionStepGroup`s. A published version's provision names the version it builds
  (`BuildsVersion`), and is the one workflow with a gate, which waits for its turn (`IsQueued`).
- **`ReleaseWorkflow`** deploys what a release ships. It is a component's rollback, with one `ReleaseStepGroup`; the
  spec version in force redeployed at one placement, also with one (`Redeploy`, read as `Redeploys`); or a component's or a
  resource's release along its spec version's path (`AlongPath`). Each environment it goes into has
  an entry gate and an exit gate, both `DestinationStepGroup`s, and between them a `ReleaseStepGroup` per slot, in the
  environment's slot order, and a `TeardownStepGroup` per placement the version no longer names there. An environment
  the version leaves altogether has the same, with teardowns only
  ([ADR015](../../architecture-decisions/adr015-releases.md)). A release along a path has a unique name, its spec
  version and, for a component, the build every deploy group carries. It records when it first deployed in production,
  and a person may give it up while it runs (`Abandon`), which records who, when and why and leaves it never retried.
- **`TeardownWorkflow`** destroys what stands at a component's or a resource's placement and ends it, for the reason a
  person gave. Each `TeardownStepGroup` waits out the grace its retention gives where something stands, unless a
  person skips it, then plans the destroy, asks on-plan and
  before-teardown policy of it, destroys, and ends the instance. A resource's may ask its module for a snapshot first. An
  environment's teardown also has a drain step group per slot: each slot's level is torn down once the slot is empty,
  and the foundation's group comes after all of them.
- **`DraftVersionPreviewWorkflow`** plans what publishing a draft environment version would change, and changes
  nothing. It has a `PreviewStepGroup` for each built level whose build the draft changes, each pinned to the draft. It
  records the draft's content hash when it is made, and answers for the draft while that is unchanged
  (`IsCurrentFor`) and while what it planned against still stands: a level built or torn down after it started to plan
  makes it stale (`DraftPreviewReader.StalenessAsync`). While it plans, the draft is held: a change to it, publishing it
  and discarding it are refused (`DraftPreviewCheck`).
- **`DrainWorkflow`** empties one slot of an environment. Its `DrainStepGroup` holds the slot instance from when it is
  reached, and waits in its `empty` step while placements stand there. Unless the slot is kept, the slot level's
  `TeardownStepGroup` comes after it; a slot with no level of its own is ended by the drain group's own `decommission`
  step. Kept, it ends once the slot is empty.
- **`DriftCheckWorkflow`** asks whether what stands at a component's or a resource's placement is still what its tool
  left there, and changes nothing. Its one `DriftCheckStepGroup` is laid out from the deployment it checks and holds
  the placement: `resolve`, `init` and `drift`, with no policy step. Whether one can be asked is `RefusalAt`:
  something stands, and a module built it.

A **drain step group** is not an instance step group: it runs no tool, and the Orchestrator passes its steps. It holds
its slot all the same (`StepGroup.Holds`), so a group execution records which instance it holds and what type of group
it is (`GroupType`), and the reached event says so, so nothing starts a tool's plan half for it.

A **destination step group** is not an instance step group either: it runs no tool and holds nothing, and the
Orchestrator passes its steps. As an environment's entry gate on the path, it has `policy` (promotion time), which
holds the approvals that policy asks for, then `destination`, labelled "Queue". On-release policy comes first
because it sets the queue's discipline. As the entry gate of an environment the version leaves, it has `destination`
only. As an exit gate, it has one step, `exit`, which passes as it is reached. A release step group behind an entry
gate has no instance until it is entered: `ReleaseWorkflow.Place` binds it to the placement made then.

A workflow belongs to the component, resource or environment whose page lists it. Each **instance step group** records,
when the workflow is made, the instance it acts on, the environment and slot it is in, the tool and the versions it
was asked with. A foundation sits under every slot, so its group also names the slot whose targets and values it uses.
A group nothing applies to is marked inactive before it is reached (`GroupExecution.MarkInactive`), with why: a
foundation that already stands as asked, or a slot emptied since the workflow was made. It holds nothing, and the
groups after it read it as passed.

### The instance lease

An instance step group holds its instance from when it is reached until it ends: `GroupExecution.HoldsInstance`, over
the instance it works on (`InstanceId`). A unique index over the executions that hold an instance is the lease, so at
most one piece of work in Lembos acts on an instance at a time. A save that would make a second holder is refused.

### What a destination waits for

A release's destination waiting for a component or resource its version reads to be built records it:
`GroupExecution.AwaitsDependency`, kept until the step moves otherwise. It is stored and indexed, so the end of that
dependency's work finds the destinations waiting for it and passes them (ADR015).

### A step's transcript

When a step that prints ends, its output is sealed as a transcript. `StepExecution.Transcript` says where it is stored,
how long it is and its digest; the text itself is in the transcript store, under the step execution's id
([ADR013](../../architecture-decisions/adr013-observability.md)). Each try at a step numbers its output chunks under
the group execution's interruptions plus one. So when a step is tried again after its worker went away, its chunks
never get the same numbers as the first try's.

Retention removes a transcript once its step ended longer ago than the age the Orchestrator is set to keep it. The step
keeps its size, line count and digest, its first and last lines, when the transcript went and the policy that removed
it.

A step that fetches keeps the key and type `fetch` whatever its source. Its label names what it gets with the act its
source's type does: `Clone github.com/acme/modules//eks at eks/v1.0.0` for a Git repository,
`Pull ghcr.io/acme/charts/web:1.4.2` for an OCI artifact.

### How a workflow is read

A workflow is read as a page draws it (`WorkflowDetailReader`). Beside its groups and executions it says what the work
is called, what a check or a reading found, who started it, what its plans would change, what it waits on, its graph,
and whether a retry, giving up a release, or an approval by the reader would be taken now. The server works these out
so that every client reads them the same way.

A release along a path is titled by what it ships: a resource's by its spec version ("Release 1.0.0"), a component's
by its build and the spec version it ships with ("Release 1.1.0 with spec 1.0.0"), since a component's build is mostly
released again with a new spec version. Where the same version was released before, its revision ends the title
("Release 1.0.0 (r2)"). Its `name` stays its identifier.

A check's `answer` is read from its steps' reports, in the order the groups are laid out. All well, it is the words
they all say ("Reachable", "Available", "Signs in as ci-bot"), or "Passed" where they say different ones. Otherwise it
is the first that is not well, with its group's label where the check has several groups ("Unauthorized: Git
sources"). A check that ran and found something wrong has succeeded as work, so its answer, not its status, says how
its subject stands (ADR012).

**Activity** lists the work about a subject, newest first, narrowed by type and by the latest attempt's status: an
environment's, a resource's or a component's provisions, previews, releases, teardowns and drains; an execution
target's and a credential's checks; a blueprint's checks of its versions and the readings of their sources. It lists a
subject's own work only, so an environment's leaves out the releases and teardowns of the components and resources in
it.

**Who reads a check.** A check or a reading also asks for its subject's read permission
(`ActivitySubjectResolver.MayRead`). Without it, the workflow reads as null, and the subject adds no rows and no counts:
what a check found is the subject's to show.

**A preview beside its update.** `previewComparisons` pairs a published version's provision with the newest preview of
that version made before it. Level by level, it sets what each planned side by side. A level the preview left out, or
the update passed over unchanged, agrees where the other plans no change. Where both sides name every change at a
level, the two are compared resource by resource; otherwise their counts are compared.

## Webhooks

```mermaid
graph TD
    Group["Group<br/>(Organization)"]
    Webhook["Webhook"]
    Delivery["WebhookDelivery"]
    Key["Credential, type SigningKey<br/>(Infrastructure)"]
    Catalog["WebhookEventTypes<br/>(the catalog)"]
    Subject["what an event is about<br/>group execution, workload instance, target, credential, blueprint"]
    Picked["environments, components, resources<br/>(Delivery, Catalog)"]

    Group -->|"owns"| Webhook
    Group -->|"owns"| Key
    Webhook -->|"signs with"| Key
    Webhook -.->|"subscribes to types of"| Catalog
    Webhook -.->|"narrowed to, by id"| Picked
    Delivery -->|"owed to (cascade)"| Webhook
    Delivery -.->|"about, by type and id"| Subject
```

### Webhook

A group's endpoint, an aggregate owned by a `Group` through the restricted foreign key every owned entity has. Two
webhooks of one group never post to one URL; the command adding or re-pointing one refuses it, naming the webhook that
already does. It posts over HTTPS, or HTTP to `localhost` or a name under `.localhost`, and never to a URL with a
login in it. It is sent the catalog's types it subscribes to, and may be narrowed to environments (`EnvironmentIds`)
and to components and resources (`SubjectIds`). Its connection is `Pending` until its endpoint accepts a test event,
then `Connected`.

`Wants(type, environment, subjects)` is the one question publishing asks of it: connected, not paused, subscribed to
the type and — for a workflow group's or an instance's type — let through by its narrowing. On each dimension it
narrows, an event passes only by naming one of its picks: its environment is one of `EnvironmentIds`; any of its
subjects is one of `SubjectIds`. An event without the dimension does not pass it — a foundation's or a slot's group
names no component or resource. A check's types are never narrowed. `HearsOf(entity)` asks the same of an
environment's, a component's or a resource's events, for that entity's page.

Both lists are converted columns of ids rather than foreign keys: publishing reads a group's webhooks whole, and an
environment or component removed leaves an id that never matches again. What may be picked — owned by the group, or by
a subgroup when `IncludeSubgroups`, and reached by the caller — is checked by the command adding or changing it
([ADR020](../../architecture-decisions/adr020-webhooks-and-the-event-catalog.md)).

The signing key is a credential rather than a column, so it is protected, issued and audited as every other secret is,
and rotated with the overlap a receiver changes over in. The key and its retiring predecessor are the credential's
(see [Infrastructure](../infrastructure/structural-model.md)). The restricted key means the credential cannot go while
the webhook posts.

### WebhookDelivery

One event owed to one webhook — an aggregate of its own, so recording an outcome never contends with somebody editing
the webhook. Unique per event id and webhook; removed with its webhook. It holds the CloudEvent exactly as it is sent,
written when it is owed and never after, and how sending it went: `Pending`, `Sent` or `Failed`, with the last status
code and error.

It refers to its subject by type and id, never a navigation: the body already says everything about it a receiver is
told, as it was when the event happened. Indexed by webhook and time for the log, and by time alone for the sweep.

### The catalog

`WebhookEventTypes` is the domain's half of the catalog: each subscribable type's name and family, in the order a picker
lists them, and the test event's name. A webhook's `EventTypes` is checked against it. What each type carries is the
Application layer's half — `WebhookEventCatalog`, a definition per type with its one-line description and its payload
record — because it is the contract with receivers, declared beside the records it is exported from.

| Family      | Types                                                                                                                                                                                                                                                                            |
|-------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Workflows` | `workflow.group.awaiting-approval`, `workflow.group.approved`, `workflow.group.rejected`, `workflow.group.started`, `workflow.group.succeeded`, `workflow.group.failed`, `workflow.group.cancelled` — an instance step group's, and a release destination's approval and failure |
| `Checks`    | `check.failed`, `check.recovered`                                                                                                                                                                                                                                                |
| `Instances` | `instance.drifted`, `instance.drift-resolved` — drift found at a component's or a resource's placement, and drift put right                                                                                                                                                      |
| —           | `webhook.verification`, the test event: sent to every webhook, subscribed to by none                                                                                                                                                                                             |

Every name is prefixed `dev.lembos.`. A payload names what it is about as `{type, id, name}` (`WebhookEntityV1`) and its
owning group as `{id, name}` (`WebhookGroupV1`), so a receiver reads one shape for every reference.

---

← [Automation — Domain Model](./README.md) · [Domain index](../README.md) · [Automation — Lifecycle](./lifecycle.md) →
