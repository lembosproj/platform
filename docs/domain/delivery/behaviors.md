# Delivery — Behaviors

## Publish an environment and realise its slots

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Environment
    participant Targets as IExecutionTargetRepository
    participant Foundation as FoundationInstance
    participant Instance as SlotInstance
    participant Provision as ProvisionWorkflow

    Targets-->>Environment: validate targetRef exists, is active, and carries required capabilities
    PlatformTeam->>Environment: new Environment("payments/prod", Dedicated, Production, platformGroupId)
    PlatformTeam->>Environment: PublishNewVersion("1", blueprintVersion, targets, [de, se], declaredOutputs)
    Environment-->>Environment: raise EnvironmentVersionPublishedDomainEvent (should start work)

    Environment->>Foundation: new FoundationInstance(environment, Desired(version)) — one per environment
    loop each declared slot with no instance yet
        Environment->>Instance: new SlotInstance(environment, slotName, Desired(version, slot))
        Instance->>Instance: BindTargets(version.EffectiveTargetsFor(slot)) — raise EnvironmentInstanceTargetBoundDomainEvent per key
    end

    Environment-->>Provision: ForVersion — the foundation's group, then a group per slot level (ADR012)
    Note over Provision: the gate waits for its turn#59; each level's policy step asks before-deploy policy of its plan
    Provision->>Foundation: RecordOutputs — RecordDeployment(made by the group execution), RecordObservedState — Pending → Live
    Provision->>Instance: RecordRealizationOutputs — the foundation's outputs, merged onto every slot
    loop each slot's group, once the foundation's passed
        Provision->>Instance: RecordOutputs — RecordDeployment, RecordRealizationOutputs(its own, merged)
        Instance->>Instance: RecordObservedState(observed) — Pending → Live
    end
```

The targets are named on the version (or, with `AllowsCrossTargetSlots`, overridden per slot) and
validated at publish, not searched for when a slot is built. Binding happens **once, here**, from that
already-decided set, and is recorded on the instance. Nothing re-derives it on a later deployment; a key the
version names later is bound when the slot is next built.

Publishing refuses a version whose target does not exist, is decommissioned, is the wrong type for its blueprint's
tools, or lacks a required capability. That is better than an environment that looks available and fails when a slot
is built later. Publishing also refuses a version where some slot's set answers nothing for a key a level's tool
needs: the key a module keeps its state under, each provider its module needs, and a chart's cluster.

Every publish makes a provision workflow of the environment (ADR012). It waits for its turn behind the environment's
earlier work, then builds the foundation and every realised slot not being emptied. A foundation that already stands
as the new version asks is passed over as unchanged where the slots have a level of their own. Each slot's level is
planned even when it stands, so a version that changes only a declared output finds no changes, skips its apply, and
records the version reaching the slot. With no slot level, the foundation is planned the same way.

## Draft a version, section by section, and publish it

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Environment
    participant Version as EnvironmentVersion (draft)

    PlatformTeam->>Environment: StartDraftVersion("1.1.0", blueprintVersion, target, copyFrom: version in force)
    Environment->>Version: copy slots, outputs, values — on the blueprint version and target chosen
    PlatformTeam->>Environment: SetDraftBlueprintVersion / SetDraftTarget / SetDraftSlot / SetDraftSlotOrder / SetDraftOutput / SetDraftInput
    Environment->>Version: one section, its own rules — put back whole if one refuses
    Environment-->>Environment: raise EnvironmentVersionAmendedDomainEvent
    PlatformTeam->>Environment: PublishVersion(draftId) — refused while its readiness withholds anything
    Environment-->>Environment: raise EnvironmentVersionPublishedDomainEvent (should start work)
```

The blueprint version and a target are chosen when the draft is started, so no version is ever without either
(ADR017). A rule a section owns — a duplicate slot, say — is refused at that section. The rules spanning sections are
one readiness reading (`Environment.ReadinessOf`, with what other aggregates say added under `EnvironmentSections`):
every required dimension carried, every `Declared` output declared, nothing declared over what the blueprint
publishes, every required input answered, nothing placed here stranded, and no occupied or undrained slot dropped. The
version's `readiness` field shows it, and publishing refuses from it.

While a preview of the draft plans, the draft is held: a change to any section, publishing it and discarding it are
refused, naming the preview, until it has planned or is cancelled (ADR012). The slots each slot depends on are set
together (`SetDraftSlotOrder`), since what one depends on decides where the others go. An order naming a slot the draft
lacks, or one that loops, is refused.

## Add a slot, or retire one

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Environment
    participant New as SlotInstance (sg)
    participant Old as SlotInstance (se)

    PlatformTeam->>Environment: PublishNewVersion("2", …, slots [de, se, sg])
    Environment-->>Environment: raise EnvironmentVersionPublishedDomainEvent (should start work)

    Note over New: sg is declared and has no instance
    Environment->>New: realise, bind, provision

    PlatformTeam->>Old: Drain(deadline, reason)
    Old-->>Old: raise EnvironmentInstanceSlotStateChangedDomainEvent
    Note over Old: se takes no rollouts#59; slotDrainPlan names what stands there and what moving it needs

    Note over Old: once se's drain plan is empty
    PlatformTeam->>Environment: PublishNewVersion("3", …, slots [de, sg])
```

Changing the slot set is a version publish, so it has an author, a diff, and an audit entry. Adding a slot
is one publish. Retiring one is two acts, and the second is refused until the first has done its work: the
slot's instance must be draining, or torn down, and nothing may still stand in it. Instances are keyed by slot
**name**, so `de` is the same destination across both versions.

Cordoning, uncordoning and draining act on the slot's instance (`cordonSlot`, `uncordonSlot`, `drainSlot`, each with
an optional reason). Their rules are the slot state's ([Lifecycle](./lifecycle.md#slot-state)).

Draining is where the owners of what stands in the slot come in. A release of any spec version still naming the slot
is refused, and a draft naming it is blocked at publish. Each refusal says what to do instead: publish a spec version
that no longer names the slot, then tear down what stands there. Every such placement reads "must leave" on its
component's or resource's page, and `placementsInDrainingSlots` lists them all. Past a drain's **deadline**, the drain
plan and each placement still standing read as overdue, and the owners are told once (`MarkDrainOverdue`, run by a
trigger due at the deadline). The platform removes nothing. Draining a draining slot again moves the deadline, and the
drain already waiting goes on.

Subdividing an undivided environment is the same shape: the named slots arrive beside the `default`, and
publishing that version drains the default's instance in the same save.

## Drain a slot, and tear it down

```mermaid
sequenceDiagram
    actor Operator
    participant Instance as SlotInstance (se)
    participant Drain as DrainWorkflow
    participant Orchestrator
    participant Worker

    Operator->>Drain: drainSlot(se)
    Drain-->>Instance: Draining (nothing new lands, nothing is rolled out)
    Note over Drain: the drain group holds se from here
    loop when the drain is reached, and each time a placement leaves se
        Orchestrator->>Drain: PassEmpty — waits while placements stand
    end
    Orchestrator->>Drain: empty passed
    alt the slot is kept
        Note over Drain: ends#59; se stays drained
    else se has a slot level
        Drain->>Worker: plan -destroy, policy and its approvals, destroy (the slot level's teardown group)
        Worker->>Orchestrator: decommission
        Orchestrator-->>Instance: TornDown, generated targets removed
    else se has no level of its own
        Orchestrator-->>Instance: TornDown by the drain group's own decommission
    end
```

`drainSlot` makes a `DrainWorkflow` of the environment and marks the slot draining. Its drain group holds the slot
instance, so no other work acts there while it waits. The Orchestrator looks when the group is reached and whenever a
placement leaves the slot (`WorkloadInstanceTerminatedDomainEvent`), and passes the `empty` step once the slot is
empty. Then, unless the person kept the slot, the slot level's teardown group destroys what the level built, once its
`policy` step has asked before-teardown policy of the destroy plan.

A slot's teardown stops at its slot level, even from the last slot: the foundation every slot shares is taken only by
`tearDownEnvironment`. That is one `TeardownWorkflow` of the environment, refused at once where before-teardown policy
blocks it. Every slot drains and has its level torn down as above, in parallel, and the foundation's group comes after
all of them. A drain or an environment teardown cancelled or rejected before a destroy starts makes each drained slot
schedulable again, since nothing was taken away; one that completes clears each slot's drain as it ends it. With no
slot standing and no foundation deployment, it is refused, and the environment's `teardownRefusal` says so by the same
rule.

Once its foundation is torn down, the environment's `rebuild` says what `rebuildEnvironment` would bring back — every
torn-down slot the version in force declares — and why it cannot now, by the rule the command uses
(`EnvironmentRebuild`). A version's impact says the same where the draft would be published over a torn-down
environment: a caution that publishing builds nothing, and what Publish and rebuild would build
(`publishEnvironmentDraft` with `rebuild`).

A placement's teardown waits out the grace of the spec version that placed it only where something stands there
(`WorkloadInstance.GraceBeforeDestroy`): one no apply completed at, or whose kept state records no resources
(`StateFile.HoldsNothing`), has nothing to lose. Whoever may tear it down may skip
a grace being waited out (`skipGrace`, with a reason the audit log keeps); decommission policy still judges the destroy.

Workloads are not cascaded. Each is its owners' to move or terminate, and the drain plan says which: each row offers
its owner a teardown (`tearDownWorkloadInstance`, refused for anyone who does not reach the placement). The drain plan
names the drain that holds the slot (`drainWorkflowId`). Before a drain, the drain sheet shows the same plan, so what
draining would take is read where the drain is decided.

## A placement is made when something is deployed

Publishing a spec version places nothing (ADR005). When a release enters a destination, or a rollback is asked for,
the placement in each slot is made where there is none and moved to the release's spec version where there is
(`DeliveryPlacementResolver.EnsureForRolloutAsync`). It goes through the same delivery plan as publishing, so a slot
the version does not want, or a rule refuses, is refused at the rollout with the plan's reason. A placement therefore
exists only where something has been deployed, and a new version takes effect at the next rollout of each place.

The placement's desired state is resolved against the destination's `SlotInstance`, for the outputs a blueprint wires
into, and against the target its tool would run under (`ToolTargetResolver`). That is the same answer the first step of
work at the placement gets, so `target.*` resolves here as it will there.

## Draft a spec version, section by section, and publish it

```mermaid
sequenceDiagram
    actor Developer
    participant Spec as InstanceSpec
    participant Version as InstanceSpecVersion (draft)
    participant Validator as IInstanceSpecInputValidator

    Developer->>Spec: StartDraftVersion("1.1.0", blueprintVersion, copyFrom: version in force)
    Spec->>Version: copy the seed's content, on the blueprint version chosen
    Developer->>Spec: SetDraftBlueprint / SetDraftDelivery / SetDraftInputs / SetDraftRetention / SetDraftNotes
    Spec-->>Spec: raise InstanceSpecVersionAmendedDomainEvent (when the content or notes changed)
    Developer->>Validator: readiness — the publish checks, each problem under its section
    Developer->>Spec: PublishVersion(draftId) — refused while the validator finds anything
```

The draft exists from the first sheet, which asks for the blueprint version it runs, so no version is without the
schema its values are read against (ADR017). Each part is saved on its own:

- **Built against** is the one blueprint version the version runs everywhere and checks its values against
  (`SetDraftBlueprint`). Changing it keeps the values; one the new version no longer takes is named under Inputs.
- **Destinations & release path** is one graph: a stage per environment it runs in, which is a node of the path.
  Placement and path are one command (`SetDraftDelivery`). An environment or slot kept keeps its overrides, and one
  dropped takes them with it. The slots go in the environment's own order unless the stage sets rounds of its own
  (`PlacementIntentEntry.SlotRounds`, ADR015). A version with no path of its own is drawn in the order its releases
  walk anyway.
- **Inputs** are layered: Common, an environment it runs in, and a slot there
  ([structural model](./structural-model.md#a-specs-values-come-in-layers)). A layer exists once it is added and until
  it is removed, which clears what it set. A layer below Common shows what a placement there would be given
  (`GetInstanceSpecVersionValuesQuery`). An override for an environment or slot the placement does not name is
  refused.

Nothing a draft says is checked against the blueprint while it is saved. The draft's `readiness` is the validator's
problems filed by section, so the band and a refused publish are one reading.

## Deploy a build at one placement

A build reaches a placement only through a release ([ADR015](../../architecture-decisions/adr015-releases.md)). Each
slot a destination covers has a release step group, which deploys as any apply does
([ADR012](../../architecture-decisions/adr012-workflows.md),
[Automation — Apply at its instances](../automation/behaviors.md#apply-at-its-instances)).

```mermaid
sequenceDiagram
    participant Destination as Destination step group
    participant Group as Release step group
    participant Worker as InstanceStepGroupPlan / InstanceStepGroupApply (worker)
    participant Placement as WorkloadInstance
    actor Approver

    Destination->>Placement: entered — placed, and moved to the release's build
    Destination-->>Group: bound to the placement, then reached — takes it and starts its plan half
    Note over Group: tool from the blueprint version (Helm), target by that tool
    Worker->>Group: resolve, init, render, diff (fingerprint), policy — on-plan and before-deploy
    alt blocked by an enforcing policy
        Group-->>Group: policy fails, and nothing after it runs
    else approval asked for by policy
        Approver->>Group: DecideWorkflowStep, every policy at once — never the person who asked for the work
    end
    Group-->>Worker: the policy step passed — starts the apply half
    Note over Worker: the chart's own rollout parameters decide how the<br/>replacement happens inside the target
    Worker->>Group: upgrade, only while the new diff matches the approved one
    Worker->>Placement: status — RecordOutputs records the deployment, made by the group execution
```

A rollout carries no rollout plan. Whether the target replaces the old version all at once or shifts
traffic over ten minutes is decided by the chart's parameters.

`GroupExecution.Approve` refuses the person who asked for the work and refuses the same approver twice for one policy,
because a policy asking for an approver is asking for a second person to have looked. It also refuses anybody the
policy's scope does not admit: the group that owns the work, or it and the groups above it
([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)). A group whose policy step asks nobody goes
from its plan to its apply without one.

## Cancel work at an instance

```mermaid
sequenceDiagram
    actor Operator
    participant Group as GroupExecution
    participant Cancel as InstanceStepGroupCancelWorkflow
    participant Halves as The group's plan and apply halves
    participant Tool as Tool activity

    Operator->>Group: CancelGroupExecution(group, reason)
    alt at rest — no step runs, as while a policy step waits for approvals
        Group-->>Group: every open step cancelled at once
    else a step runs
        Group-->>Group: raise GroupExecutionCancellationRequestedDomainEvent
        Group-->>Cancel: started through the trigger table, in the workflow's partition
        Cancel->>Halves: cancel {workflowId}-{attempt}-{groupKey}-plan / -apply
        Halves->>Tool: cancellation, on the tool's next heartbeat
        Tool->>Tool: SIGINT, grace period, kill only if it will not stop
        alt the tool stopped
            Tool->>Group: the step ends cancelled with its transcript#59; the rest are cancelled
        else it had to be killed
            Tool->>Group: the step ends failed with its transcript
        end
    end
```

How the tool is stopped, and what the next group's `init` cleans up after it, is ADR012's (§"Cancel stops the tool").
A group whose workflow is gone altogether is found by the Worker's liveness sweep
([Automation — Settle what nothing runs](../automation/behaviors.md#settle-what-nothing-runs-and-let-transcripts-go)).

## A geographic rollout is an environment's slot order

```mermaid
sequenceDiagram
    actor Developer
    participant Release as ReleaseWorkflow
    participant SE as Slot prod/se
    participant DE as Slots prod/de and prod/at
    participant SG as Slots prod/sg and prod/hk

    Developer->>Release: CreateComponentRelease(build) — laid out along the path, slots in their order
    Release->>SE: prod entered — se depends on nothing, so it is deployed first
    Note over SE: the smallest market is checked before going further
    SE-->>DE: de and at depend on se — deployed once se's group has passed
    DE-->>SG: sg and hk depend on de and at — deployed once both have passed
```

An environment declares that order once: each slot names the slots it depends on, and a release entering the
environment deploys to each slot once the slots it depends on are deployed (ADR005, ADR015). It lives here because no
single group can see past the instance it is deploying. It works because slots subdivide one environment. With one
environment per country these would be unrelated promotions with nothing tying them together.

## Fall out of date and catch up

```mermaid
sequenceDiagram
    participant Work as RecordOutputs (work at the instance)
    participant Instance as WorkloadInstance / SlotInstance

    Work->>Instance: RecordObservedState(observed, observedAt)
    alt observed matches desired
        Instance-->>Instance: up to date
    else observed diverges
        Instance-->>Instance: out of date (a level raises EnvironmentInstanceOutOfDateDomainEvent)
    end

    Note over Instance: an older observation is ignored — out-of-order<br/>reports must not overwrite a newer reading

    Work->>Instance: RecordObservedState(matching, later)
    Instance-->>Instance: up to date (a level raises EnvironmentInstanceUpToDateDomainEvent)
```

One sequence for both instance types, because the comparison and the ordering guard are the same: what stands not
being what is asked for is **out of date** (`IsOutOfDate`), never drift — what stands is what Lembos applied, and work
changes it ([ADR005](../../architecture-decisions/adr005-delivery-model.md)). What brings it up to date differs: a
workload instance by a deployment, an environment instance by building again the level whose build signature is
behind. Each is a workflow that a person, a release or a publish asks for. A level's up-to-date event lets a release
waiting for a slot there look again. A workload instance raises none: it is out of date only while a release is under
way or after one failed, which its workflow says.

**Only work at the instance observes.** The Orchestrator records an instance's observed state when work there records
what it built (`RecordOutputs`), and nothing else reports: there is no scheduled observation. Out of date is therefore
known as of the last work that built the instance, and lasts until the next. The events fire on the transition only;
re-announcing on every observation would flood the bus for as long as it lasted.

## Record what a drift check found

```mermaid
sequenceDiagram
    participant Check as RecordDrift (a drift check's drift step)
    participant Instance as WorkloadInstance

    Check->>Instance: RecordDriftCheck(finding)
    alt the finding checked a deployment no longer standing, or is the same again
        Instance-->>Instance: nothing changes
    else it found drift, and the instance had not drifted or had other drift
        Instance-->>Instance: keep it, raise WorkloadInstanceDriftDetectedDomainEvent
    else it found the same drift as the check before
        Instance-->>Instance: keep it, raise nothing
    else it found nothing, and the instance had drifted
        Instance-->>Instance: keep it, raise WorkloadInstanceDriftResolvedDomainEvent (Check)
    end
```

A change made by hand against the cloud or the cluster is **drift**, which no observation reports: the versions still
match. Only the tool can say what changed outside it, so a drift check asks it (ADR012), and the instance keeps the
latest finding (`DriftFinding`) with a fingerprint of what it found. The fingerprint holds each resource changed,
deleted, extra or no longer in the state, and the names of what changed in it, never the values, which a computed attribute changes on every
refresh. Drift is said when it is first found, and again only where a check finds other drift, so the owners are told
of each finding once. A new deployment puts back what the tool built, so the finding stops counting, and the instance
says so (`…DriftResolvedDomainEvent`, by `Deployment`) where it had drifted.

## Check for drift on a schedule

```mermaid
sequenceDiagram
    participant Sweep as Drift sweep (Worker, as the Drift Reconciler)
    participant Orchestrator
    participant Instance as WorkloadInstance

    Sweep->>Orchestrator: driftChecksDue(take)
    Orchestrator->>Instance: DriftCheckDue(now, interval)
    Orchestrator-->>Sweep: placements due, none held by other work
    loop each placement
        Sweep->>Orchestrator: startDueDriftCheck(instance)
        Orchestrator-->>Sweep: the drift check, or nothing where it is no longer due
    end
```

A live placement with something standing is due a check once its latest is older than the interval, or where none was
made. The interval and the sweep's schedule are in [platform configuration](../../platform-configuration.md). The
Orchestrator decides what is due, and each check the sweep starts is the check a person asks for. One held by other
work is passed over, and one checked or held since it was listed starts nothing, so a call made twice starts one check.

## Provision a resource and wire it up

```mermaid
sequenceDiagram
    participant Publish as PublishInstanceSpecVersion
    participant Release as ReleaseWorkflow
    participant Instance as Resource's instance
    participant Consumer as Consuming component

    Publish->>Release: ReleaseResourceVersion, through a trigger — one release per version (ADR015)
    Release->>Instance: placed, or repointed, as each destination is entered
    Note over Release: tool from the blueprint version — Terraform, OpenTofu or Helm
    Release->>Release: each place: plan → policy, and its approvals → apply → outputs
    Release->>Instance: RecordDeployment(made by the group execution, outputs)
    Consumer->>Instance: read the deployment's outputs to resolve connection details
```

A resource's spec version is provisioned by its release, made when the version is published: one workflow placing it
destination by destination (ADR015). Nobody asks for a resource's build by hand. What stands, and what it published, is
the instance's deployment, so a consumer reads it whatever made it. A chart publishes nothing of its own: its outputs
are read from the mappings its blueprint level declares.

## Release a build

```mermaid
sequenceDiagram
    actor Developer
    participant Ask as CreateComponentRelease
    participant Release as ReleaseWorkflow
    participant Pass as PassReleaseDestinations
    participant Placement as WorkloadInstance
    actor Approver

    Developer->>Ask: build, and the spec version in force or one named
    Ask->>Release: AlongPath — per environment an entry gate, a deploy per slot carrying the build, departures, an exit gate
    Release-->>Pass: the first entry gate reached
    Pass->>Pass: policy — on-release policy reads the subject and the build
    Pass->>Approver: policy — waits for the people each on-release policy asks for, from its scope
    Approver->>Pass: DecideDestination, every policy at once
    Pass->>Pass: destination — waits for a freeze, a suspension, a build, other work, the queue
    Pass->>Placement: placed, and moved to the release's build
    Pass->>Release: the deploys behind it are reached — each asks before-deploy policy of its own plan
```

A component's release is made from one build and walks the path of its spec version, an environment at a time: each is
entered through its entry gate and left through its exit gate (ADR015). Its contents are fixed when it is made, so "the
artifacts verified in staging are the artifacts that reached production" holds for the declaration around the build
as well as the build. A build quarantined after the release was made fails the next entry gate, saying why.

**A version's path says what each entry gate asks, before a release is made.** The spec's `entryGates` give, per
environment a version that is not withdrawn runs in, what the gate's on-release evaluation asks of the subject
there, and the freeze and the suspension a release would wait on (ADR015).

**The stage is read from the environment, never supplied by the caller.** On-release policy and the path decide
where a release may go; nothing a caller sends says what stage an environment is. Publishing refuses a path that
enters production straight after release while it also deploys below production, so production is reached from below.

## Leave a place by intent

```mermaid
sequenceDiagram
    actor Developer
    participant Spec as InstanceSpec
    participant Release as ReleaseWorkflow
    participant Pass as PassReleaseDestinations
    participant Placement as WorkloadInstance (prod/eu-west)

    Developer->>Spec: draft 1.4.0, placed in prod/eu-north only
    Spec-->>Developer: readiness — caution: leaves prod · eu-west, uninstalled once the release has reached prod
    Developer->>Spec: PublishVersion(1.4.0)
    Developer->>Release: CreateComponentRelease(build, 1.4.0)
    Release->>Release: enter prod — deploy eu-north, then an uninstall group for eu-west, then exit prod
    Pass->>Placement: entering prod — StartTerminating#59; its teardown group asks before-teardown policy of its plan
    Release->>Placement: after eu-north is deployed — uninstall, then decommission — TornDown
```

A version that stops naming a place ends the placement there, through the release that carries it. When and in what
order it goes is ADR005's (§"A placement is made when something is deployed"). Where the version leaves an environment
altogether, the release draws it as a "Leaving" stage beside its path. The draft says what it leaves before it is
published, as a caution under Destinations & release path, in the words the release acts on.

The draft also cautions about a slot it places in that its environment has not built yet. A release cannot deploy there,
and waits at that stage until the environment's provision builds it, by the same rule the release's destination waits
on (`EnvironmentProvision.AwaitsItsBuild`). It is a caution, not a refusal: the environment may be built before the
release reaches it. The draft names each such environment (`unbuilt`), and the page offers to leave it out of the
version, joining the path around it.

## Roll back

```mermaid
sequenceDiagram
    actor Operator
    participant Instance as Component's instance
    participant Ask as RollBackToDeploymentCommand
    participant Rollback as ReleaseWorkflow
    participant Worker

    Operator->>Instance: its deployments, and which can be returned to (canBeReturnedTo)
    Operator->>Ask: rollBackToDeployment(instance, made by)
    Ask->>Ask: the deployment can be returned to#59; its build is not quarantined#59; the slot takes rollouts#59; the place is free
    Ask->>Instance: desired build and spec version are the deployment's
    Ask->>Rollback: RollBack(component, place: build, returns to) — refused at once where before-deploy policy blocks it
    Rollback->>Worker: plan, policy with instance.is-rollback and the approvals it asks for, upgrade, status
    Worker->>Instance: RecordDeployment(rollsBack: true) — what stood ends as rolled back
```

A rollback returns to a **deployment**, named by the group execution that made it. The choices are the instance's own
([structural model](./structural-model.md#what-stands-is-a-deployment-held-by-its-instance)), and the Portal offers
"Roll back to this" exactly where `canBeReturnedTo` says so. It is an apply like any other (ADR012): the build is
checked against quarantine again before it is applied, and a rollback that fails has undone nothing. Only a
component's instance is rolled back.

## Redeploy the version in force

`RedeployInstanceCommand` runs the spec version in force at one placement again, a component's or a resource's, and
makes no new version (ADR012). It puts back what drifted, and makes again what was deleted or torn down. A placement
torn down is the same record again (`Reinstate`), with the build it ran before.

`RedeployCheck` decides whether it may, and answers with the reason where it may not. The command and the placement's
next step both use it, so the page offers only what the command accepts. Among its refusals: the version in force has not
been released here yet, the version no longer names the slot, the build is quarantined, and releases are frozen or
suspended. `adopt` names resources the latest drift check found outside the state, which the run imports.

---

← [Delivery — Lifecycle](./lifecycle.md) · [Domain index](../README.md) · [Delivery — Domain Event Catalog](./domain-events.md) →
