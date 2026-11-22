# Delivery — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md),
versioning in [ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md), and the
four-phase model in [ADR005](../../architecture-decisions/adr005-delivery-model.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Delivery is where declarations become running software. It holds three groups of things:

- **Intent** — `InstanceSpec` (developer), `Environment` (platform), and `PlacementRule` (the pair): what
  should exist, where, and in what shape. A component's configuration is its spec's values.
- **Observation** — `WorkloadInstance`, `SlotInstance` and `FoundationInstance`: what is actually there, and the
  `Deployment` that stands there.
- **Kept state** — `StateFile`: the Terraform state Lembos keeps for what stands at an instance.

The work that closes the gap between intent and observation is not Delivery's. It is a workflow
([Automation](../automation/README.md), [ADR012](../../architecture-decisions/adr012-workflows.md)), releases included.
Delivery says what the work reads, and records on the instance what it built.

The module's central claim is that **desired and observed state are separate, recorded facts**. The gap
between them is drift. An apply at the instance closes it, and the platform shows the drift until one does.

**Both layers are modelled the same way.** A workload has an abstract package, a versioned
declaration, a placement, and an instance. So does the environment it lands in.

| Phase              | Software / Resource                    | Environment                                   |
|--------------------|----------------------------------------|-----------------------------------------------|
| Abstract package   | `Blueprint` (Component, Resource)      | `Blueprint` (Environment)                     |
| Declarative intent | `InstanceSpec` → `InstanceSpecVersion` | `Environment` → `EnvironmentVersion`          |
| Physical target    | `PlacementRule`                        | `ExecutionTarget`, bound when a slot is built |
| Observed reality   | `WorkloadInstance`                     | `SlotInstance`                                |

---

## Ubiquitous language

| Term                    | Meaning                                                                                                                                                                              |
|-------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Environment**         | Where software is delivered — dev, staging, a PR preview, production. Versioned and platform-owned. The unit of promotion and governance.                                            |
| **EnvironmentVersion**  | One published declaration of an environment: its blueprint version, execution targets and required capabilities, slots, declared outputs and input values. Immutable once published. |
| **EnvironmentStage**    | Where an environment sits in the pipeline: dev, test, staging, prod. A closed, ordered set.                                                                                          |
| **EnvironmentType**     | How an environment is provisioned and shared: Shared or Dedicated.                                                                                                                   |
| **SlotDefinition**      | One instance-slot an environment offers, declared on a version. Identified by name, described by dimensions, able to override the version's declared outputs.                        |
| **SlotDimension**       | One labelled axis distinguishing a slot — `country=DE`, `region=eu-west-1`.                                                                                                          |
| **EnvironmentOutput**   | One fact an environment publishes, read as `environment.outputs.*`. **Declared** on a version, or **produced** by a level's build onto an instance.                                  |
| **EnvironmentTarget**   | One execution target a version names, under the `TargetKey` a module asks for it by, and the region its provider is pinned to. Bound to a slot when the slot is built.               |
| **SlotInstance**        | One environment in one slot: its desired and observed state, the target it is bound to, and what its instance produced.                                                              |
| **InstanceSpec**        | A Component's or Resource's environment-agnostic declaration of intent, versioned and developer-owned.                                                                               |
| **InstanceSpecType**    | What a spec declares: Component or Resource.                                                                                                                                         |
| **InputValue**          | One value supplied for a blueprint input: the input it fills and a `ValueExpression` that says it.                                                                                   |
| **PlacementRule**       | Which workloads may be placed into which environments, and on which slots at most.                                                                                                   |
| **WorkloadSelector**    | Which workloads a rule covers — by business domain, system, subject, owner, or blueprint type. Unset fields mean any.                                                                |
| **EnvironmentSelector** | Which environments a rule covers. Unset fields mean any.                                                                                                                             |
| **PlacementMode**       | `Allow` or `Deny`. Deny is what makes "every domain except payments" expressible.                                                                                                    |
| **AllowedSlots**        | A rule's optional ceiling: the concrete *(environment, slot)* pairs an admitted workload may occupy. Empty permits any slot.                                                         |
| **PlacementIntent**     | Where a spec version wants to run: at most one entry per environment, each naming the exact slots it occupies.                                                                       |
| **PlacementResolver**   | The stateless domain service matching rules against a workload context.                                                                                                              |
| **SecretReference**     | A pointer to a secret in a vault — path, key, optional version. Never the value; a module mounts it.                                                                                 |
| **WorkloadInstance**    | One building block in one slot of one environment: its desired and observed state.                                                                                                   |
| **DesiredState**        | The pins and resolved values an instance should be running.                                                                                                                          |
| **ObservedState**       | What the execution plane last reported, plus health.                                                                                                                                 |
| **Deployment**          | What a completed apply left standing at an instance: the group execution that made it, what it was built from, its outputs, and how it ended.                                        |
| **ToolContext**         | What a tool works from at an instance: a module tool's state, address and providers, or a chart's release and namespace. Worked out once, when the work starts.                      |
| **ProviderTarget**      | One provider configuration a module is given: the provider by local name and alias, the target that configures it, and its region.                                                   |
| **InstanceType**        | What an instance is an instance of: Component, Resource, Foundation (the landing zone) or Slot (a slot's level on top of it). Policy reads it as `instance.type`.                    |
| **InstanceOperation**   | Apply or Destroy: whether work at an instance builds what it is of or takes it away. Policy reads it as `instance.operation`.                                                        |
| **StateFile**           | The Terraform state Lembos keeps at one instance's address: the versions its tool wrote, and the lock a group execution holds.                                                       |

---

← [Infrastructure — Behaviors](../infrastructure/behaviors.md) · [Domain index](../README.md) · [Delivery — Structural Model](./structural-model.md) →
