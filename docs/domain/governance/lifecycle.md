# Governance — Lifecycle

## Policy

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Suspended: Suspend(reason)
    Suspended --> Active: Resume
    Active --> Archived: Archive(reason)
    Suspended --> Archived: Archive(reason)
    Archived --> Active: Restore
```

Suspended and Archived are separate states because turning a guardrail off temporarily and retiring it
are different acts. A suspended policy is expected back; an archived one is not. An operator
suppressing a noisy guardrail during an incident should be visibly distinct from a platform team
retiring one.

`EffectiveVersion` returns null unless the policy is Active, so suspension genuinely stops evaluation. Work already
waiting for the approvals it asked for stops waiting for them: suspending or archiving releases them, and a step that
then owes nobody passes (see [Automation — Behaviors](../automation/behaviors.md)). The policy's `waitingWork` lists
that work beforehand, for whoever may suspend or archive it, each with the other policies it would still wait for.

Archiving deprecates every published version, so no version of a retired policy still looks like a
live guardrail. Restoring does not republish them: restoring says the policy may be used again, not
that every version deprecated along the way is trustworthy.

## PolicyVersion

The shared version machine: Draft → Published → Deprecated → Withdrawn. A draft is started empty or from another
version, edited section by section, renamed or discarded; published only when its readiness withholds nothing.

---

← [Governance — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Governance — Behaviors](./behaviors.md) →
