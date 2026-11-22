# Delivery — Domain Event Catalog

`WorkflowTriggerMap.For` decides which events start work (see [ADR007](../../architecture-decisions/adr007-execution-and-synchronization.md)).
Every event in this module either says that convergence work now exists, or that something already running may no
longer be valid, or it records a fact.

## Environment

| Event                                        | Trigger                               |
|----------------------------------------------|---------------------------------------|
| `EnvironmentCreatedDomainEvent`              | constructor                           |
| `EnvironmentRenamedDomainEvent`              | `Rename`                              |
| `EnvironmentDescriptionChangedDomainEvent`   | `UpdateDescription`                   |
| `EnvironmentVersionPublishedDomainEvent`     | `PublishNewVersion`, `PublishVersion` |
| `EnvironmentVersionStatusChangedDomainEvent` | version transitions                   |
| `EnvironmentVersionAmendedDomainEvent`       | a draft's sections                    |
| `EnvironmentVersionDiscardedDomainEvent`     | `DiscardDraftVersion`                 |
| `EnvironmentReleasesFrozenDomainEvent`       | `FreezeReleases`                      |
| `EnvironmentReleasesUnfrozenDomainEvent`     | `UnfreezeReleases`                    |
| `EnvironmentArchivedDomainEvent`             | `Archive`                             |
| `EnvironmentRestoredDomainEvent`             | `Restore`                             |

## SlotInstance and FoundationInstance

Both levels of an environment raise these events, and name the slot where there is one. A `null` slot name is the
environment's foundation, and its wording says so ("The foundation live", "Drift found in the foundation"). The events
about bound targets, published outputs and slot state are a slot's alone.

| Event                                                      | Trigger                                                                  |
|------------------------------------------------------------|--------------------------------------------------------------------------|
| `EnvironmentInstanceCreatedDomainEvent`                    | constructor                                                              |
| `EnvironmentInstanceDesiredStateChangedDomainEvent`        | `SetDesiredState`, on change                                             |
| `EnvironmentInstanceTargetBoundDomainEvent`                | `BindTargets`, per key bound                                             |
| `EnvironmentInstanceRealizationOutputsRecordedDomainEvent` | a level's build is recorded                                              |
| `EnvironmentInstanceBecameLiveDomainEvent`                 | first non-absent observation                                             |
| `EnvironmentInstanceSlotStateChangedDomainEvent`           | `Cordon`, `Drain`, `Uncordon`: who acted and why, and a drain's deadline |
| `EnvironmentInstanceOutOfDateDomainEvent`                  | observation diverges                                                     |
| `EnvironmentInstanceUpToDateDomainEvent`                   | observation converges                                                    |
| `EnvironmentInstanceHealthChangedDomainEvent`              | `RecordHealthCheck` / observation                                        |
| `EnvironmentInstanceTerminatingDomainEvent`                | `StartTerminating`, at a teardown's `decommission`                       |
| `EnvironmentInstanceTerminatedDomainEvent`                 | `CompleteTermination`                                                    |
| `EnvironmentInstanceReinstatedDomainEvent`                 | `Reinstate`                                                              |

## PlacementRule

| Event                                        | Trigger                                           |
|----------------------------------------------|---------------------------------------------------|
| `PlacementRuleCreatedDomainEvent`            | constructor                                       |
| `PlacementRuleRenamedDomainEvent`            | `Rename`                                          |
| `PlacementRuleDescriptionChangedDomainEvent` | `UpdateDescription`                               |
| `PlacementRuleChangedDomainEvent`            | selector, allowed slots, mode, or priority change |
| `PlacementRuleSuspendedDomainEvent`          | `Suspend`                                         |
| `PlacementRuleResumedDomainEvent`            | `Resume`                                          |
| `PlacementRuleArchivedDomainEvent`           | `Archive`                                         |
| `PlacementRuleRestoredDomainEvent`           | `Restore`                                         |

A rule change never relocates an instance that already exists. Where a live instance runs is the binding on its
`SlotInstance`, which no rule reaches. A rule is read again at the next rollout.

## InstanceSpec

| Event                                         | Trigger                               |
|-----------------------------------------------|---------------------------------------|
| `InstanceSpecCreatedDomainEvent`              | constructor                           |
| `InstanceSpecVersionPublishedDomainEvent`     | `PublishNewVersion`, `PublishVersion` |
| `InstanceSpecVersionStatusChangedDomainEvent` | version transitions                   |
| `InstanceSpecVersionAmendedDomainEvent`       | a draft's sections                    |
| `InstanceSpecVersionDiscardedDomainEvent`     | `DiscardDraftVersion`                 |
| `InstanceSpecReleasesSuspendedDomainEvent`    | `SuspendReleases`                     |
| `InstanceSpecReleasesResumedDomainEvent`      | `ResumeReleases`                      |

## WorkloadInstance

| Event                                            | Trigger                                               |
|--------------------------------------------------|-------------------------------------------------------|
| `WorkloadInstanceCreatedDomainEvent`             | constructor                                           |
| `WorkloadInstanceDesiredStateChangedDomainEvent` | `SetDesiredState`, on change                          |
| `WorkloadInstanceBecameLiveDomainEvent`          | first non-absent observation                          |
| `WorkloadInstanceDriftDetectedDomainEvent`       | a drift check finds drift, or other drift than before |
| `WorkloadInstanceDriftResolvedDomainEvent`       | a check finds none, or a deployment puts it back      |
| `WorkloadInstanceHealthChangedDomainEvent`       | `RecordHealthCheck` / observation                     |
| `WorkloadInstanceTerminatingDomainEvent`         | `StartTerminating`                                    |
| `WorkloadInstanceKeptDomainEvent`                | `Keep`                                                |
| `WorkloadInstanceTerminatedDomainEvent`          | `CompleteTermination`                                 |
| `WorkloadInstanceDrainOverdueDomainEvent`        | `MarkDrainOverdue`, once its slot's deadline passed   |
| `WorkloadInstanceReinstatedDomainEvent`          | `Reinstate`                                           |

## StateFile

The state Lembos keeps at an instance's address ([ADR012](../../architecture-decisions/adr012-workflows.md)). Locking
and writing it are a group execution's progress, which the versions and the lock record. Releasing a lock by hand is
somebody's act.

| Event                               | Trigger       | Audit entry?                           |
|-------------------------------------|---------------|----------------------------------------|
| `StateFileLockedDomainEvent`        | `TryLock`     | No — progress, which the state records |
| `StateFileUnlockedDomainEvent`      | `Unlock`      | No — progress, which the state records |
| `StateFileWrittenDomainEvent`       | `Write`       | No — progress, which the state records |
| `StateFileForceUnlockedDomainEvent` | `ForceUnlock` | Yes                                    |

## Announcements

Every event also announces its aggregate on the entity-activity subscription, for pages rather than workflows
([ADR013](../../architecture-decisions/adr013-observability.md)). A slot's instance is announced on its environment,
and a workload's instance on its environment and its subject.

---

← [Delivery — Behaviors](./behaviors.md) · [Domain index](../README.md) · [Governance — Domain Model](../governance/README.md) →
