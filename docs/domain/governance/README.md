# Governance — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md),
versioning in [ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md), and the
authorization layering in [ADR006](../../architecture-decisions/adr006-three-layer-authorization.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Governance answers one question: **should this happen?** Given an intent — deploy this, tear that down
— evaluate conditions and return Pass, Warn, or Fail. That is `Policy`.

*Where* should this happen is not a Governance question. A rule stating which workloads an environment
admits, and in how many slots, is delivery intent rather than a guardrail, so it lives in
[Delivery](../delivery/README.md) as `PlacementRule`.

Governance decides whether an intent may proceed; Delivery decides what runs where. Neither has a
field the other would read.

The module also holds `AuditLog`, the persisted form of the domain events the platform raises: one entry per event,
reading as the event's own sentence, kept as [Retention](./behaviors.md#retention) describes.

---

## Ubiquitous language

| Term                          | Meaning                                                                                                                                                                           |
|-------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Policy**                    | A guardrail: a scope saying what it governs, and versioned rules saying what it requires. Produces Pass, Warn, or Fail.                                                           |
| **PolicyVersion**             | One immutable version of a policy's rules, enforcement mode, and evaluation phase.                                                                                                |
| **PolicyRule**                | One condition on a known `PolicyFact`, a type each: a **presence** rule, a **comparison** to a value, a **membership** of a set, or a **pattern**.                                |
| **PolicyFact**                | A fact about the intent being evaluated that a rule may address. A closed set, every member of which the work at an instance supplies.                                            |
| **PolicyScope**               | Which entities a policy governs — by type, or by naming specific entities. The only place a policy names anything.                                                                |
| **PolicyApprovalRequirement** | How many distinct people must agree to work a version covers, and its **ApproverScope**: the group that owns the work, or it and the groups above it (the default). Names nobody. |
| **PolicyEnforcement**         | Enforce (block), Warn (require approval), Audit (record only).                                                                                                                    |
| **PolicyEvaluationPhase**     | When a policy fires: OnPlan, BeforeDeploy, OnRelease, BeforeTeardown.                                                                                                             |
| **PolicyFacts**               | Everything known about one intent, keyed by fact field. A closed collection, so "not supplied" and "supplied as empty" stay distinguishable.                                      |
| **PolicyRuleOutcome**         | What one rule concluded: Satisfied, Violated, or **Indeterminate** — the last meaning its fact was never supplied.                                                                |
| **PolicyDecision**            | One version's verdict about one intent — Allowed, Denied, Warned, or Undecided — carrying the version id that decided.                                                            |
| **PolicyAsks**                | What a version asks of an intent read before every fact is known: its decision on the facts given, and the checks and conditions left to the facts still to come.                 |
| **PolicyEvaluation**          | The recorded outcome of one policy version against one piece of work. Kept in an `EvaluatePolicy` step's report, in [Automation](../automation/README.md).                        |
| **AuditLog**                  | Who did what, when, and what changed — one entry per domain event, with the event's sentence, the entity's name then, and its payload as JSON. The actor is a Principal.          |
| **AuditRetention**            | How long an entry is kept, and how many of each entity's are kept whatever their age. Each batch retention removes leaves an entry of its own, so the trail says where it starts. |

---

← [Delivery — Domain Event Catalog](../delivery/domain-events.md) · [Domain index](../README.md) · [Governance — Structural Model](./structural-model.md) →
