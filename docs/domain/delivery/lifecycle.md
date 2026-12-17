# Delivery — Lifecycle

## Environment

The shared version machine — Draft → Published → Deprecated → Withdrawn — applied to
`EnvironmentVersion`, plus an aggregate-level status:

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Archived: Archive(reason)
    Archived --> Active: Restore
```

Archiving refuses new versions and stops new instances being realised. It does not touch the instances
already running: an environment nobody may publish into is not an environment that has vanished, and
tearing its instances down as a side effect would be the most destructive silent act in the model.
Draining is a slot's state on its `SlotInstance`, one slot at a time — see below.

## SlotInstance

```mermaid
stateDiagram-v2
    [*] --> Pending: intent recorded
    Pending --> Live: first non-absent observation
    Live --> TearingDown: StartTerminating
    Pending --> TearingDown: StartTerminating
    TearingDown --> TornDown: CompleteTermination
    TornDown --> Pending: Reinstate
```

A slot ends at the end of its **drain** or of its **environment's teardown** (ADR012). Both workflows wait for the slot
to empty first. The workflow's `decommission` step then ends the slot: what stood ends as decommissioned, the targets
the level generated are removed, and the outputs it published are cleared. Its drain, or a cordon, is cleared with
them (`CompleteTermination`): nothing lands on a slot that is gone, so it reads as torn down only. For a slot with a
level of its own, this happens once that level is destroyed.

A slot's drain never takes the foundation, even from the last slot on it. Only an **environment teardown** does, after
every slot's group, and it ends the `FoundationInstance` the same way.

`Reinstate` brings a torn-down slot back as the version in force declares it. It is the same instance, so its history
reads as one line, and it is schedulable again. `Recreate` does this with a provision workflow in the same save. The
workflow builds the foundation where what stands there is not what the version asks for, then the slot's level
(ADR012). Nothing new is published, so there is no release. Publishing never does this on its own: a slot somebody
destroyed is not one a later version should quietly rebuild.

An environment whose foundation was torn down comes back as a whole. `rebuildEnvironment` reinstates every torn-down
slot the version in force declares and makes one provision that builds the foundation and then those slots. Publishing a
draft with `rebuild` reinstates them in the same save as the publish, so the version's own provision builds them. A
slot torn down on its own, under a standing foundation, comes back with its Recreate.

The lifecycle says whether the instance **stands**, and nothing about whether work may land there. That
is the slot's state (below), a separate field: "we are moving work off eu-west" and "eu-west is being torn down"
are different facts, and one field could not hold both. A slot being emptied still reports when it is out of date
while it still serves.

**Live is not standing.** A slot turns `Live` on its first observation: its slot level built, or — where it builds
nothing of its own — its foundation. `IsStanding` is live *and* its slot level built at least once where its version
has one. It is what takes rollouts and new placements (`SlotAdmission`), what a destination converges on, and what the
environment's band counts. A slot built once and asked for a newer version stands on what it has.

## FoundationInstance

```mermaid
stateDiagram-v2
    [*] --> Pending: environment first realised
    Pending --> Live: foundation built
    Live --> TearingDown: environment teardown starts
    Pending --> TearingDown: environment teardown starts
    TearingDown --> TornDown: its destroy completes
    TornDown --> Pending: Reinstate
```

The landing zone every slot of an environment stands on, one per environment. It is made when the environment is
first realised, re-pinned with its slots when they are asked for the version in force, and built once, whichever
slot asked first. It is out of date on its own signature, never through a
slot. Only an environment teardown takes it, and its destroy is the last level the teardown takes. A slot of a
torn-down environment asked to stand again reinstates it first, as the same instance, so its deployments read as one
line. A foundation reinstated starts nothing of its own: the next provision that needs it builds it.

### Slot state

```mermaid
stateDiagram-v2
    [*] --> Schedulable
    Schedulable --> Cordoned: cordonSlot
    Cordoned --> Schedulable: uncordonSlot
    Schedulable --> Draining: drainSlot
    Cordoned --> Draining: drainSlot
    Draining --> Schedulable: uncordonSlot, once no drain holds it
    Draining --> Schedulable: its drain cancelled or rejected before a destroy, or its slot torn down
    Cordoned --> Schedulable: its slot torn down
    Draining --> [*]: a later version drops it once its drain plan is empty
```

Held on the `SlotInstance` and changed by `Cordon`, `Drain` and `Uncordon`. The words are Kubernetes', as a node is
cordoned and drained, because the people who act on a slot already use them.

- **Cordoned** takes no new placements, and still takes rollouts to what stands there.
- **Draining** takes neither. It refuses a release of any spec version naming the slot, and blocks such a draft at
  publish. What stands there leaves by its owner publishing a version without the slot and tearing the placement down.
- The acts build nothing, so they publish no version and start no release. Asked again for what already holds, they
  change nothing. They are refused once the slot is being torn down, and when no other slot of the environment would
  stay schedulable.
- A draining slot is never cordoned. While a drain workflow holds it, it is not made schedulable either: cancelling
  the drain is the way back.
- A drain's deadline is a notice to the owners. Once it passes, what still stands reads as overdue and its owners are
  told. It never removes anything.
- A release freeze is not a slot state. It is the environment's, unversioned, and holds rollouts too (ADR015).

Health is a separate axis, as it is for `WorkloadInstance`.

## WorkloadInstance

```mermaid
stateDiagram-v2
    [*] --> Pending: intent recorded
    Pending --> Live: first non-absent observation
    Live --> TearingDown: StartTerminating
    Pending --> TearingDown: StartTerminating
    TearingDown --> Live: Keep
    TearingDown --> Pending: Keep
    TearingDown --> TornDown: CompleteTermination
    TornDown --> Pending: Reinstate
```

`StartTerminating` is a teardown somebody asked for — a teardown workflow — or one the release of a version that no
longer names the place asked for (ADR005); `CompleteTermination` is its `decommission` step. A teardown cancelled or
rejected before its destroy started takes nothing away, so the placement is kept
(`Keep`) and stands again. `Reinstate` places a torn-down placement again when a rollout of a spec version that still
names its slot reaches it, in a slot that takes new work: the same record, so its deployments read as one line.

Health changes independently of both the lifecycle and any workflow:

```mermaid
stateDiagram-v2
    [*] --> Unknown
    Unknown --> Healthy: RecordHealthCheck
    Unknown --> Unhealthy: RecordHealthCheck
    Healthy --> Degraded: RecordHealthCheck
    Healthy --> Unhealthy: RecordHealthCheck
    Degraded --> Healthy: RecordHealthCheck
    Unhealthy --> Healthy: RecordHealthCheck
```

That independence is why an instance is a real aggregate rather than a projection of its workflows' history. Health
is never part of drift or of out of date: an unhealthy instance running exactly the right thing has an application
problem, and redeploying correct code would not help.

## Deployment

What stands at an instance is a `Deployment` on it (see the
[structural model](./structural-model.md#what-stands-is-a-deployment-held-by-its-instance)). The work that makes one
is a workflow, with a lifecycle of its own ([Automation — Lifecycle](../automation/lifecycle.md)).

```mermaid
stateDiagram-v2
    [*] --> Standing: RecordDeployment
    Standing --> Replaced: a later deployment recorded
    Standing --> RolledBack: a rollback's deployment recorded
    Standing --> Decommissioned: Decommission, at a teardown's decommission step
```

A deployment is recorded standing when the instance step group that made it reads its outputs. `EndedBy` names the
group execution whose work ended it. Every ending is final.

- **Replaced** — a later deployment was recorded at the instance. Only a replaced deployment can be returned to.
- **Rolled back** — a rollback deployed an earlier one again. Returning to it would put back a state somebody already
  took back, so it is never offered as a rollback choice.
- **Decommissioned** — a teardown took it away, and nothing stands in its place. Where nothing stands, a teardown
  changes nothing, so the history never shows something that was never built.

## Release

A release is a release workflow along its subject's path, and its lifecycle is the workflow's
([Automation — Lifecycle](../automation/lifecycle.md), ADR015). Its contents are fixed when it is made, so a version
published later changes nothing about a release already going. An environment's version is never released:
publishing it makes a provision of the environment (ADR012).

---

← [Delivery — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Delivery — Behaviors](./behaviors.md) →
