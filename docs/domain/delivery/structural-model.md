# Delivery — Structural Model

```mermaid
graph TD
    subgraph EnvIntent["Environment layer — intent"]
        Environment["Environment"]
        EnvironmentVersion["EnvironmentVersion"]
        SlotDefinition["SlotDefinition"]
    end

    subgraph SwIntent["Software layer — intent"]
        InstanceSpec["InstanceSpec"]
        InstanceSpecVersion["InstanceSpecVersion"]
    end

    subgraph Placement["Placement"]
        PlacementRule["PlacementRule"]
    end

    subgraph State["Observation"]
        SlotInstance["SlotInstance"]
        WorkloadInstance["WorkloadInstance"]
        Deployment["Deployment"]
    end

    StateFile["StateFile"]

    Component["Component<br/>(Catalog)"]
    Resource["Resource<br/>(Catalog)"]
    Artifact["Artifact<br/>(Infrastructure)"]
    BlueprintVersion["BlueprintVersion<br/>(Infrastructure)"]
    ExecutionTarget["ExecutionTarget<br/>(Infrastructure)"]
    Policy["Policy<br/>(Governance)"]
    GroupExecution["GroupExecution<br/>(Automation)"]

    Environment -->|"owns"| EnvironmentVersion
    EnvironmentVersion -->|"declares 1..n"| SlotDefinition
    EnvironmentVersion -.->|"pins its environment blueprint"| BlueprintVersion
    EnvironmentVersion -.->|"names targets"| ExecutionTarget
    SlotDefinition -.->|"may override targets"| ExecutionTarget

    InstanceSpec -->|"owns"| InstanceSpecVersion

    Component -.->|"declares intent via"| InstanceSpec
    Resource -.->|"declares intent via"| InstanceSpec
    InstanceSpecVersion -.->|"runs"| BlueprintVersion
    InstanceSpecVersion -.->|"values may read outputs of"| Resource
    InstanceSpecVersion -.->|"values may read outputs of"| Component

    PlacementRule -.->|"admits workloads into"| SlotDefinition
    PlacementRule -.->|"caps the slots of"| WorkloadInstance

    SlotDefinition -->|"realised as"| SlotInstance
    SlotInstance -.->|"Desired pins"| EnvironmentVersion
    SlotInstance -.->|"bound to"| ExecutionTarget

    WorkloadInstance -->|"runs in"| SlotInstance
    WorkloadInstance -.->|"Desired pins"| BlueprintVersion
    WorkloadInstance -.->|"Desired pins"| Artifact

    WorkloadInstance -->|"holds"| Deployment
    SlotInstance -->|"holds"| Deployment
    GroupExecution -.->|"made"| Deployment
    GroupExecution -.->|"builds or takes away"| WorkloadInstance
    GroupExecution -.->|"builds or takes away"| SlotInstance
    GroupExecution -.->|"locks and writes"| StateFile

    Policy -.->|"gates"| GroupExecution
```

Work at an instance is a workflow's group, and its `GroupExecution` is an aggregate of
[Automation](../automation/structural-model.md) ([ADR012](../../architecture-decisions/adr012-workflows.md)). Its
edges to Delivery are carried out in the Application layer rather than by an aggregate. When a group reads what its
level published (`RecordOutputs`), the same unit of work records the deployment on its instance and what now stands
there as observed. For an environment's level, it also merges the outputs onto the slots that read them and
materialises the targets the level generates. A teardown's `decommission` step ends the instance. A domain method
cannot reach across an aggregate boundary, so the group execution records its step and a handler applies the rest.

Ids and value objects follow the rules of every module:
[ids are assigned by the domain](../../architecture-decisions/adr003-domain-modeling.md#ids-are-assigned-by-the-domain),
and [value objects are never shared](../../architecture-decisions/adr003-domain-modeling.md#value-objects-are-never-shared).

## What work at an instance reaches, and works from

The first step of an instance step group (`ResolveConfiguration`) works out two things when the group starts. Its
report keeps them, and the later steps, the group's sessions and its state access all read that report.

**The target its tool works against** ([ADR011](../../architecture-decisions/adr011-execution-targets.md)): one
target, or none for a module that reaches nothing and whose state Lembos keeps. `ToolTargetResolver` decides it, with a
target for every provider configuration the module needs, from what the slot reaches: its binding, and what its
version names that is not bound yet. A session is opened only on a target the report uses.

**What its tool works from**: `ToolContext`, one record per tool. A module tool's (`TerraformContext`,
`OpenTofuContext`) is a `ModuleContext`: its state, its state address and a `ProviderTarget` per provider. Whatever
reads a module's state or providers asks the base and never the tool's name. A chart's (`HelmContext`) is the release
and namespace it is installed as.

The address is one per subject in its slot (`StateAddressResolver.AddressOf`): `{environment}/foundation` for the
foundation, `{environment}/{slot}/slot` for a slot level, and `{environment}/{slot}/{subject}` for anything else.

`StateMoveCheck.EnsureStays` refuses work that would keep a module's state somewhere other than where the instance's
deployment keeps it: another backend, another place in one, or another target under the key. A teardown is not
checked: it takes the context of the deployment it undoes.

## The state Lembos keeps

A `StateFile` per address holds what Lembos keeps of a module's state: the last versions its tool wrote, each with how
many resources it records, and the lock
a group execution holds. A write under the held lock refuses another lineage or an older serial. `ForceUnlock`
releases any lock, as somebody's audited act. The bytes are in the store transcripts are kept in, encrypted
([ADR013](../../architecture-decisions/adr013-observability.md)).

Access to it is issued to one step of a group (`issueStateAccess`), and is refused once the group has ended. A
preview's group and a drift check's read and lock their state, and never write it
([ADR012](../../architecture-decisions/adr012-workflows.md)). A lock names the work holding it, so a page shows which
work to follow before anybody releases it by hand.

## How resolution works

Producing one `DesiredState` is the module's central computation:

```text
InstanceSpecVersion    (developer: what the blueprint's schema asks the spec side for)
        ×
PlacementRule          (the pair: which environments, and how many slots)
        ×
SlotInstance    (destination: the slot, its declared outputs, its instance outputs)
        ↓
DesiredState           (pinned blueprint version, artifact, resolved values)
```

Every element is an explicit pin. Nothing resolves to "latest", because a pin is what makes a
deployment reproducible and lets two environments legitimately differ.

**Which blueprint realises a thing is not part of this computation.** The Component or Resource names its
Blueprint in the Catalog, and the blueprint's parameters decide what a size class means.

The provenance references on `DesiredState` — `InstanceSpecVersionRef` and `EnvironmentVersionRef` —
record why the pins are what they are, and are excluded from equality. Two states pinning identical
versions are not in drift because the reasoning was recorded differently.

## Instances are one family

An `Instance` is one place something stands in an environment, and every type of it is a class of its own (ADR003,
ADR005), as blueprints are:

| Type                 | Is                                                      | Keyed                              |
|----------------------|---------------------------------------------------------|------------------------------------|
| `ComponentInstance`  | a `WorkloadInstance`: a component placed in a slot      | `(component × environment × slot)` |
| `ResourceInstance`   | a `WorkloadInstance`: a resource placed in a slot       | `(resource × environment × slot)`  |
| `SlotInstance`       | an `EnvironmentInstance`: one slot of an environment    | `(environment × slot)`             |
| `FoundationInstance` | an `EnvironmentInstance`: an environment's landing zone | `(environment)`                    |

- **The base holds what every instance has**: its type, its environment, its lifecycle, and when it was last asked
  for, observed and healthy. A type holds its own rules: a resource instance refuses an artifact.
- **One table**, `Instances`, told apart by `Type`. A slot is one per name in its environment, while the placements in
  it share the name.
- **Two entity types and two permissions, one per family level**: `workload-instance` under
  `delivery:workload-instances:*`, and `environment-instance` under `delivery:environment-instances:*`.
- **What it installs carries its id and type** as labels or tags on every object it makes (ADR005).

## What stands is a deployment, held by its instance

`Instance.Deployment` is what a completed apply left standing there, and `Instance.Deployments` the last twenty,
oldest first. A `Deployment` records the group execution that made it, what it was built from, its outputs and which
are sensitive, and — once it no longer stands — how it ended and by what. Only a run records outputs; nothing writes
one by hand.

- **Recorded when an instance step group reads its outputs** (`RecordOutputs`): an apply's deployment, or a rollback
  ending the one it reverses as rolled back. An apply whose plan found no changes still records what stands. A preview
  records nothing, and the same group execution recorded twice changes nothing.
- **Ended by a teardown's `decommission` step.** Where nothing stands, nothing changes.
- **Rollback choices are read from it**: an earlier deployment that was replaced, ran a build, and ran another build,
  spec version or blueprint version than what stands (`Instance.CanRollBackTo`). A rollback names it by what made it
  (ADR012).
- **Read by everything that asks what stands**: dependency outputs, the foundation outputs a slot is given, generated
  targets, what a teardown destroys with, and the state later work must keep.
- **On the wire without outputs**: what a level published is read where its names are, and a sensitive value never
  crosses this way.

## Drift has one definition, and every instance uses it

**Out of date** is what Lembos applied not being what is asked for now (`IsOutOfDate`). For a workload instance that is
its versions or resolved values differing (`Observed.Matches(Desired)`): a release under way, or one that did not
finish. An `EnvironmentInstance` says the same of its own level, comparing a build signature (`Signature`) beside the
blueprint version and resolved values. A landing zone out of date puts the foundation out of date and no slot with it.
A slot that builds nothing of its own has no signature, and is never out of date once it stands. A change to one slot's
declaration puts that slot out of date and no other.

A component's or a resource's instance is also compared by its **inputs**: the values its standing deployment was
applied with against the values a new deploy would work out now. Inputs that differ make it out of date, never drifted.

**Drift** is what stands having changed outside Lembos (`WorkloadInstance.HasDrifted`). Only its tool can say so, so a
**drift check** (ADR012) records its finding on the instance (`DriftFinding`). A finding counts only while the
deployment it checked stands: a new deployment puts back what the tool built. The same finding again changes nothing.
A level has no drift check, so it is never said to have drifted. What a drift check counts for each tool is ADR005's.

A workload instance's **standing** combines these with what is being done to it, worked out in one place
(`InstanceStandings.Of`) from its lifecycle, its flags and the newest work at it. Work that has been reached and has not
ended holds the instance, and makes it Creating where nothing stood before, Updating where something does, TearingDown
for a teardown, or Checking for a drift check. Without such work it is TeardownStopped where its teardown ended
before finishing (it is retried or kept, from the instance), or TornDown, NotBuilt, Drifted, OutOfDate,
Unobserved or Current. `componentOverview` and `resourceOverview` list it for every place an entity is placed
([ADR005](../../architecture-decisions/adr005-delivery-model.md)).

The values are compared **as a whole, never a chosen few**. Singling any out would decide the platform
converges on that one and nothing else a chart takes, so an instance whose size class or ingress host
had been changed by hand would read as not drifted. Which of a blueprint's values matter is the
blueprint's business, and the answer is all of them.

They are canonicalised where the value is constructed — object members in name order, no insignificant
whitespace — so comparison is string equality. Two renderings of the same values differ by key order,
and a reconciler comparing them raw would report drift whenever a serialiser changed its mind.

Health is excluded. An unhealthy instance running exactly the right thing has an application problem,
and answering it as drift would send a reconciler to redeploy correct code.

`ObservedState.IsAbsent` is judged on the pins alone. A workload deliberately scaled to nothing is
*present* — it exists, and the platform put it there — while absent means the work found nothing at all.

## Work is not owned, so reach is checked against what it acts on

A workflow is a record of an act, not a thing a group possesses, so it has no owner of its own
([Automation](../automation/structural-model.md#a-workflow-is-its-definition-and-its-attempts)). Reach is checked
against the **Component or Resource, or the slot or foundation an environment's level builds**.

Reach is checked when a person decides something — requesting, approving, rejecting, cancelling, retrying — not on
the steps between. Those are moved by the execution plane, and making a workflow's progress depend on which principal
triggered an activity would stall the work halfway for reasons unrelated to it. The same applies to recording an
observation and ending an instance.

## Idempotence belongs to the commands

Every command an activity invokes returns without touching the aggregate when it is **already in exactly the state
being asked for** ([ADR007](../../architecture-decisions/adr007-execution-and-synchronization.md)). Exactly that state,
and no wider: a command naming a step its group does not have still fails.

`DecideWorkflowStep` and `DecideDestination` are human decisions, which nothing retries. Sent again once the step
ended as they would end it, they change nothing. The group execution refuses a second approval by the same person for
the same policy.

## What a rollout must be true about before it is accepted

Three checks run when a component's build is released, rather than being left to policy or discovered by an agent:

- **The build is deployable.** Quarantine exists to stop a disclosed CVE from shipping, so it cannot
  depend on a guardrail happening to be configured. It is checked again at each destination, when a deploy group
  starts, and before it applies.
- **The build was built for this component.** A digest is only meaningful about the thing it was
  built from.
- **The environment admits this workload.** A `PlacementRule` has to permit it.

The step groups add their own rules: only a component's group carries a build, and it must; a component's build is
deployed only by a release step group, never by a provision step group; only a Terraform level is planned without
being applied; and only a component's group returns to an earlier deployment.

## An environment is a versioned declaration

`Environment` accumulates `EnvironmentVersion`s through the shared version machine. The root holds
identity: name, stage, type, and the platform `Group` accountable for it. Everything decidable lives on
the version — the environment blueprint, the targets, the slots, the declared outputs, the values it
supplies to the blueprint's inputs.

An environment can be drafted and reviewed before it exists, published as an audited act, pinned by the
instances realised from it, and put out of date by the next publish.

`Environment` carries no link to a system it is "for". A single link names one system, and an
organization's answer is "these three domains" or "everything except payments" almost immediately.
Admission is a `PlacementRule` question, which is also what stops a team appearing to own a cluster the
platform has to supply ([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)).

It carries no usability status either. Whether an environment is usable is a fact about its
instances, and one field on the root can only give one answer for the whole environment — so a
production environment with a failing German slot would have to report either Available or Degraded,
and neither is true.

## Slots are declared by the version, and identified by name

A `SlotDefinition` lives on an `EnvironmentVersion`. Adding one is a decision to occupy more slots and
removing one is a decision to stop.

**Name is the identity, and there is no slot id.** A `SlotInstance` is keyed
`(environment × slot name)`, so the key survives across versions: version 2 adding `sg` creates an
instance, once `se`'s instance has drained and emptied version 3 drops it, and a `WorkloadInstance` placed in
`de` stays there throughout.

Every version declares at least one slot. A version with none could hold nothing, so it would publish
an environment that is valid and unusable. A single-slot environment declares one named `default`, so
nothing downstream special-cases an environment that is not subdivided. A version declaring named
slots cannot also declare `default`, which would be a slot nothing places into — except where the version in force
has it: that is how an undivided environment is subdivided, and publishing it drains the default's instance.

A slot's **state** — whether new work may land — is held on its `SlotInstance`, not on the declaration, so changing it
publishes no version and starts no release ([Lifecycle](./lifecycle.md)).

The slots a slot **depends on** are the environment's rollout order (`SlotDefinition.DependsOn`, none by default).
Slots depending on nothing go first, together, and each other slot once every slot it depends on has (`SlotOrder`). A
release's deploys in the environment and the environment's own provision read that order alike. Listed, the slots read
in rounds. A version depends only on slots it declares, and the order may not loop. Renaming a slot carries the slots
depending on it, and removing one drops it from theirs. The order is part of a version's content hash and not of a
slot's build signature, so re-ordering the slots rebuilds nothing.

Three invariants follow, each checked by the application layer since each is about other aggregates. An environment
keeps at least one schedulable slot. A slot of the version in force may be dropped only once its instance drains or
is torn down. And only once `slotDrainPlan` for it is empty.

A slot may override the version's declared outputs. A payment provider that differs per country is a
slot override, not a reason to fork the environment — the same role a spec's slot layer plays for its
values. Resolution reads the version's declaration, then the slot's override, then what the slot's
levels produced, so neither may name an output the blueprint publishes (ADR014): the build would win.

## A slot is not an execution target, and its binding is established once

Two countries can share one cluster in separate namespaces, so a slot's dimensions say what it is
*for* while the `ExecutionTarget` says where it runs.

**The targets are named, not searched for.** `EnvironmentVersion.Targets` names execution targets directly, each an
`EnvironmentTarget` under the `TargetKey` a module asks for it by — its provider, and an alias where it takes several
of one (`aws.network`). No entry is special: a draft is started on one, and the last is never removed. Every slot
inherits the set, unless the version sets `AllowsCrossTargetSlots`; then a slot may replace an entry under its key or
add a key ([ADR011](../../architecture-decisions/adr011-execution-targets.md)).

**Which entry work uses is its tool's to say.** A tool runs under a key — a module under the one it keeps its state in
or its module's first, a chart under `kubernetes`. `EnvironmentVersion.Unanswered` is the one place that says which
keys a slot leaves unanswered, where a cluster the blueprint builds answers `kubernetes`.

At publish the platform validates that every named target exists and takes work, that every key the blueprint's tools
need is answered for every slot, and that the targets carry the version's `RequiredCapabilities`. Technical fit itself
is derived rather than declared. `SlotInstance.BindTargets` then binds the slot's already-decided set, recorded on the
instance and changed only by an explicit act. Re-deriving it on every deployment would make editing a version relocate
work that is already running.

**One blueprint version, two levels.** `EnvironmentVersion.BlueprintVersionRef` pins the environment's blueprint
version. Every version names one: a draft is started with it (`startEnvironmentDraft`), and
`setEnvironmentDraftBlueprintVersion` changes it, because the blueprint is what promises the outputs everything placed
there reads ([ADR014](../../architecture-decisions/adr014-input-provenance.md)). Its own tool builds the
**foundation** — the shared landing zone, a VPC, a cluster, the IAM and ingress around them — and its slot tool, if it
has one, the **slot level**: what each slot *is* on top of it, a namespace say. With none, the foundation serves every
slot alone. A slot therefore names no blueprint of its own; whether it is rebuilt is its build signature under the
version's blueprint ([ADR005](../../architecture-decisions/adr005-delivery-model.md)).

**What a rollout runs against may be generated.** The target the version names is where the blueprint
is *built*. What that builds — a cluster, and a namespace in it — is materialised as a generated
`ExecutionTarget` from the blueprint's `GeneratesTargets`
([Infrastructure](../infrastructure/structural-model.md)), and a deployment picks the target of the type
its blueprint needs: the slot level's generated one, then the foundation's, then the registered one.

## An environment publishes outputs, from two places

`environment.outputs.*` is what a blueprint reads to wire itself into the environment — a VPC id,
subnet ids, a cluster endpoint, a namespace, an ingress domain. It resolves against two sources that
are one vocabulary:

| Source           | Written by                                   | Lives on                                |
|------------------|----------------------------------------------|-----------------------------------------|
| Declared outputs | the platform engineer, in a version          | `EnvironmentVersion` (slot-overridable) |
| Instance outputs | the foundation's and the slot's builds       | `SlotInstance`                          |
| Output fallbacks | the landing zone's author, for renamed names | its `EnvironmentBlueprintVersion`       |

A name is looked up in that order — the version's declaration, the slot's, what a build produced — and only where none
answers, the fallback of the environment's blueprint version (`ResolutionContexts.For`). The environment blueprint's
`Declared` outputs must be declared: publishing a version that leaves one undeclared is refused.

Declared against produced is the content-versus-observation split
[ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md) draws on `BlueprintVersion`.
Both are outputs; they differ only in who wrote them, which is why one scope reads both and a consumer
never has to know which half answered.

This is the mechanism a component already uses to read a dependency's outputs. The environment is one
more thing that publishes outputs, and every blueprint placed there reads it without declaring it as a dependency.

## An environment supplies what its blueprint opens to it

An environment version answers the inputs of its blueprint version at two levels: its own `InputValues` answer the
**foundation**, and each slot's answer the **slot level** that slot builds. Only an input the blueprint opens to the
environment at that level may be answered. A closed input is nobody's, and a `Spec` input is a developer's.

The draft's readiness checks this (`EnvironmentVersionInputs.Problems`), and publishing refuses what it finds. The
rules are the spec side's ([ADR014](../../architecture-decisions/adr014-input-provenance.md)), with two differences.
There is no environment-agnostic rule, because a version is one environment's answer. And a slot dimension of the same
name answers a required slot-level input, because an environment version knows its slots. It never answers the
foundation, which is built once and shared by every slot (ADR005).

When a level is built, the version stands where a spec would: its values are laid under the blueprint's own answers,
as a spec's are for a placement.

## A SlotInstance holds Desired and Observed

`SlotInstance` has `WorkloadInstance`'s shape, keyed `(environment × slot name)`:

- `Desired` — the pinned environment version, its environment blueprint version, the build signature of
  each level, and resolved values;
- `Targets` — every `ExecutionTarget` this slot is bound to, each under its key; empty until realised;
- `RealizationOutputs` — what the levels it stands on produced: the foundation's, shared by every
  slot, and its own slot level's;
- `Observed` — what the execution plane last reported, plus health.

`BindTargets` refuses to move a key already bound. Relocating a live environment is a
transition — drain the old target, realise onto the new one — and letting a re-resolution overwrite the binding
would make it look as though work had moved when nothing had. A key the version names later is bound beside the
others when the slot is next built.

`RecordRealizationOutputs` replaces the set wholesale, so the caller gives everything the slot publishes rather than a
delta. A slot's outputs come from two levels, so a level's build is merged onto what the slot has before it is
recorded, and the build's own names win: it has just measured them.

**An environment's levels are built by workflows, as workloads are.** The foundation and each slot level are an
instance step group of a provision, a drain or a teardown, keyed `foundation` or `slot-` and the slot's name
([Automation](../automation/structural-model.md#work-at-instances-a-provision-a-release-a-teardown-a-drain-a-preview-or-a-drift-check)).
No process type is the environment's own.

## The spec decides where; placement decides whether

Where a workload runs is two decisions with two owners. **Where it wants to run** is developer intent, on
the spec version: a `PlacementIntent` of at most one entry per environment, each naming the exact slots it
occupies, one workload instance per slot, and optionally the rounds a release deploys to them in
(`SlotRounds`; none follows the environment's order, [ADR015](../../architecture-decisions/adr015-releases.md)).
**Where it may run** is platform-owned, on `PlacementRule`. Resolution is the intersection, which is what makes
*wanted, and refused by a rule with a name* a fact the platform can state. How rules are chosen — the single most
specific match, never the union, and the permissive seeded floor — is
[ADR005](../../architecture-decisions/adr005-delivery-model.md)'s.

**The rule admits; it does not place.** It holds no count and no "every slot", which would grow as the estate changed
and make a frozen version mean more tomorrow than when it was published. "Singleton" and "every slot" are actions in
the spec editor that write slot names.

**The ceiling is concrete slots.** Each `AllowedSlots` entry is a `SlotReference` of *(environment, slot name)*, because a
bare name like `eu-west` means nothing outside the environment that declares it, and a dimension selector would admit
a slot added later just because it carried the right tag. A `Deny` rule carries none.

| Intent in a `prod` with slots de, se, sg | Governing rule's `AllowedSlots` | Result                                                            |
|------------------------------------------|---------------------------------|-------------------------------------------------------------------|
| `de, se, sg`                             | empty                           | three workload instances, one per slot                            |
| `de, se, sg`                             | `prod/de`                       | one workload instance, in `de`; `se` and `sg` reported as clamped |
| `se`                                     | `prod/de`                       | refused at publish — the author chooses                           |

If a rule narrows later, resolution drops the unlisted slots and reports them as `Clamped`, since a published version
cannot be asked to choose again. A manual placement into an unlisted slot is refused at the act.

Resolution reports two failures apart. "No rule admits this workload here" is a configuration gap. "Rules admit it but
no matching slot is live" is a capacity problem, and reporting them alike would send an operator to edit rules when they
needed to add capacity. A draining slot is neither: the resolver reports it apart, as wanted and being emptied, because 
the fix is a new spec version that picks another slot. A slot that is declared and not built yet is reported apart too,
as unbuilt: nothing can be placed there now, and a release made meanwhile still goes there once the environment's
provision has built it (ADR015).

The rule lives in Delivery rather than Governance. It answers *what may run where*, which is delivery;
Governance answers *should this act happen*, evaluated against intent at a phase.

## Rollout mechanics belong to the blueprint

How a new version replaces the old inside one instance is a blueprint parameter
([ADR005](../../architecture-decisions/adr005-delivery-model.md)). A workflow therefore has no rollout plan and no
strategy. What the platform keeps is the sequencing only it can see — across slots and environments, and pausing for a
human between them — which is a release ([ADR015](../../architecture-decisions/adr015-releases.md)).

## Developer intent versus what the platform builds

`InstanceSpec` is developer-owned. Its version names the environments and slots it wants and the values
its blueprint asks for — never a cluster or a concrete size. `Environment` and `PlacementRule` are
platform-owned and supply exactly those: what an environment is made of, and whether a workload may land
there. The same declaration becomes a container in a PR environment and a managed instance in production.

Ownership enforces the split, per
[ADR006](../../architecture-decisions/adr006-three-layer-authorization.md): a developer reaches their own
`InstanceSpec` and not the `Environment` it lands in. Their relationship to an environment is admission,
not possession.

The spec also holds the one operational say its owners have over releases: **suspending them** — every
environment, or the environments and stages named — with a reason, until resumed
([ADR015](../../architecture-decisions/adr015-releases.md)). It is not versioned: it declares nothing about how the
subject runs. The environment's counterpart is its release freeze.

## A spec declares what its blueprint asks for

`InstanceSpecVersion` supplies the inputs its blueprint leaves to the spec and carries no workload fields of
its own. There is no replica count and no port list, because there is no field every blueprint wants: a
chart that takes a replica count asks for one, and a scheduled job asks for a cron expression and no
ports.

**One spec type for components and resources.** `InstanceSpecType` discriminates, as
`InstanceType` does for the instance the spec resolves into. Without it a Resource would have no
declaration of its own — provisionable, but not declarable.

**It pins its blueprint version.** `InstanceSpecVersion.BlueprintVersionRef` names the blueprint version the spec
version runs everywhere it lands, and the inputs its values are checked against. One field for both questions, so
publish-time validation is never a guess: the values are checked against exactly what will run. Holding one
environment back is releasing an older spec version there. A version naming a blueprint the subject is not built from,
or a draft or withdrawn blueprint version, is refused.

## A spec's values come in layers

A version's own values (Common) hold everywhere it runs. A `PlacementIntentEntry`'s `InputOverrides` lie over them in
that environment, and its `SlotOverrides` over those in one slot it names
(`InstanceSpecVersion.ValuesFor(environment, slot)`). A layer exists apart from what it says, so one added and not yet
given a value is kept. An override for a slot the entry does not occupy is refused: it would be saved and never read.

Each environment and slot layer carries **merge rules**, one per input or per property of one (`InputMergeRule`).
Common has none: it is the base, as a default is. **A layer stores only its differences**: saving a layer drops what
equals the layer above (`InputLayering.Differences`), whoever writes it.

| Rule       | An object or a map                                                | A list                                                                                           |
|------------|-------------------------------------------------------------------|--------------------------------------------------------------------------------------------------|
| none       | Member by member over the layer above                             | Replaced                                                                                         |
| `Merge`    | Member by member; one written whole is laid member-wise           | Items matched on `Key` laid over the one above, the rest appended; plain values added if missing |
| `Override` | Instead of the layer above: what it leaves out is the blueprint's | Replaced, parts of items above dropped                                                           |

A component's configuration is one of these inputs — `config` on the sample chart — so it is pinned by the release
that names the spec version, and attributed to the layer that set each value. What a destination shares across
components is an output its environment version declares, read as `environment.outputs.<name>`. A value may be a
secret: a pointer to a vault path, key and version, which the module mounts. The value never passes through the
platform (ADR014).

## A spec supplies values, and the blueprint says which it may

Each `InputValue` names an input of the blueprint version, or a path within one (`ingress.host`, `ports[0].port`), and
says it with a `ValueExpression`: a literal, a reference, a template, a derivation or a secret. It is the same
expression the blueprint uses for its own answers, because "where does this value come from" does not change with who
is answering.

A map's entry is a value of its own, named by its key. A key with a dot, a bracket or a quote, as Kubernetes keys
usually have, is written in quotes: `nodeSelector["kubernetes.io/os"]`. `ValueName` in `Lembos.Core` is the one
grammar the Portal writes names in and the Orchestrator reads them by. Joined at a dot, such a key was read as a path
and placed as nested objects.

**The aggregate enforces only what it can see**: that each value is internally coherent, and that no input is filled
twice. Whether the spec side may fill an input is a question about the blueprint's input rows, so
`IInstanceSpecInputValidator` answers it in the application layer. Its refusals are ADR014's
(§"Each side's values are checked against the rows when it publishes"). The same checks are a draft's readiness, each
problem under the section it is about. A draft is saved without them: a draft resolves nothing, and refusing to save a
half-written one would stop an author on the way to a shape that is fine.

## A dependency reference presupposes a catalogue edge

Publishing refuses a reference to an entry the subject does not already declare a `CatalogDependency` on. Otherwise
the catalogue and the delivery model would write the same edge from two directions, and the relations map would not
draw it. **Refused rather than created silently**: declaring the dependency is a catalogue act with its own permission
and audit entry, and a spec publish quietly adding an edge to somebody else's picture of the estate is a permission
escalation.

A reference names a **catalogue entry, never an instance**. A resource's instance is keyed on
**(resource × environment × slot)**, so naming the entry is not naming concrete infrastructure, and the
environment-agnostic rule survives. A dependency may target a component as well as a resource. Which instance is read
is ADR014's (§"Which instance a dependency is read from"). A release waits at its destination for that instance to be
built (ADR015). An output its tool marked sensitive is never read.

**Cycles are refused at publish, over spec versions rather than subjects.** A release waits for what it reads, so a
loop would leave each waiting for the other. Two subjects may legitimately reference each other's outputs across
different versions, and a rule over subjects would refuse a graph that is acyclic. The refusal names the path.

**An output the target never publishes is prevented at authoring and reported at deployment.** A declared output is a
promise, and only a deployment is the fact.

**A reference is stored decomposed**: its scope, the name it reads and, for a dependency, the entry, with the entry
indexed. Stored as text it would go stale on rename, could not be walked as a graph, and would make "what references
this" a substring scan that cannot tell two similarly named entries apart. That is also why input values are a table
rather than a serialised column. It makes one question cheap: archiving a `Resource` or `Component` is refused while
any published or deprecated spec version reads one of its outputs, and the refusal names the subject, the version and
the outputs.

## Placement checks the environment contract

A component or resource version that names the environment blueprints it runs on lands only where it fits
(`EnvironmentFit`): the environment is built from one of them, and every `environment.outputs.*` name the version
reads is published by the environment blueprint version it pins, declared by the environment version or the slot, or
covered by a fallback. A version that names none fits anywhere it can run: every key its tool needs — where a module
keeps its state, each provider it reaches, a chart's cluster — is answered in each slot it occupies, as
`EnvironmentVersion.Unanswered` decides.

Asked twice, against what is true then. A spec version's intent is refused an environment it does not fit when it is
published, naming what is missing. An environment version is refused when its new blueprint version would strand
something already standing there — the readers are the blueprint versions its placements pin — and the impact analysis
names them before publishing, along with the readers each output fallback still serves.

---

← [Delivery — Domain Model](./README.md) · [Domain index](../README.md) · [Delivery — Lifecycle](./lifecycle.md) →
