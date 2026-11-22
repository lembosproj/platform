# Infrastructure — Lifecycle

## Blueprint

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Deprecated: Deprecate(reason)
    Active --> Archived: Archive(reason)
    Deprecated --> Archived: Archive(reason)
    Deprecated --> Active: Restore
    Archived --> Active: Restore
```

Deprecating a blueprint deprecates every published version, so nothing new chooses any version of it
while existing pins keep resolving. Archiving refuses new versions entirely.

Restoring leaves previously deprecated versions deprecated. Restoring says the blueprint may be used
again; it does not assert that a version someone deprecated for cause is trustworthy.

## BlueprintVersion

The shared version machine — Draft → Published → Deprecated → Withdrawn — plus an independent
availability axis, written by connection checks. Draft → Published requires it to be `Available` with no
digest mismatch ([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)); after
that, it moves on its own as the artifact does:

```mermaid
stateDiagram-v2
    [*] --> Unknown
    Unknown --> Available: RecordAvailability
    Unknown --> NotFound: RecordAvailability
    Unknown --> Unauthorized: RecordAvailability
    Unknown --> Unreachable: RecordAvailability
    Unknown --> DigestMismatch: RecordAvailability
    Unknown --> Error: RecordAvailability
    Available --> NotFound: artifact deleted upstream
    Available --> DigestMismatch: tag moved
    NotFound --> Available: artifact restored
    Available --> Unknown: draft re-pointed (SaveDraftSourceUnchecked)
```

Reporting Available requires the resolved digest. Without it there is nothing to detect a moved tag
against on the next check.

This machine is the version's one answer, made from every level's fetch. Beside it, each level keeps what its own
fetch found last (`OwnArtifactAvailability`, `SlotArtifactAvailability`), for its page to show; those gate nothing.

## ExecutionTarget

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Draining: SetDrainingStatus(reason)
    Draining --> Active: SetActiveStatus
    Active --> Decommissioned: Decommission
    Draining --> Decommissioned: Decommission
```

Decommissioned is terminal: a decommissioned target cannot be drained or reactivated, because the
underlying surface is gone.

A **generated** target (its origin a `GeneratedOrigin`) takes none of these transitions by hand —
every hand-edit command refuses it. It follows the level that built it: `SyncGenerated` when that level
reports again, which also brings a retired target back to `Active` (its surface was built again), and
`RemoveGenerated` when that level is torn down — the row goes with it, since nothing is left for it to describe.

## Credential

A credential is registered, changed and removed in the Portal. One the installation declares is declared, reconciled
and removed by the Orchestrator's start instead. A signing key is made, rotated and removed only with its webhook.

There is no retired state: sources find a credential by prefix, and a retired one would stay a candidate for matching.
Removing it removes what it opens. Removing one that an execution target in service names is refused, and so is a
start that would stop declaring one.

Its own check (what its issuer says) and each type of source it opens carry the same verification axis an execution
target has. Each target that names it records its own answer as well:

```mermaid
stateDiagram-v2
    [*] --> Unknown: opened (check asked for)
    Unknown --> Reachable: RecordSourceAccessVerification
    Unknown --> Unauthorized: RecordSourceAccessVerification
    Unknown --> Unreachable: RecordSourceAccessVerification
    Reachable --> Unauthorized: token revoked upstream
    Reachable --> Unknown: Rotate / ReplaceSourceAccess
    Unauthorized --> Unknown: Rotate / ReplaceSourceAccess
```

## Artifact

```mermaid
stateDiagram-v2
    [*] --> Available
    Available --> Quarantined: Quarantine(reason)
    Quarantined --> Available: ReleaseFromQuarantine
    Available --> Unavailable: MarkUnavailable(reason)
    Quarantined --> Unavailable: MarkUnavailable(reason)
```

Only `Available` is deployable. Quarantine blocks deployment everywhere, including to an environment
where the artifact is already running — stopping it spreading further is the point.

---

← [Infrastructure — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Infrastructure — Behaviors](./behaviors.md) →
