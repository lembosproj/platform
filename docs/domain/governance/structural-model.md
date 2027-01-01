# Governance — Structural Model

```mermaid
graph TD
    Policy["Policy"]
    PolicyVersion["PolicyVersion"]
    PolicyRule["PolicyRule"]
    PolicyScope["PolicyScope"]
    PolicyFact["PolicyFact"]
    Approval["PolicyApprovalRequirement"]

    AuditLog["AuditLog"]

    Step["EvaluatePolicy step<br/>(Automation)"]
    Principal["Principal<br/>(Organization)"]

    Policy -->|"owns"| PolicyVersion
    Policy -->|"has"| PolicyScope
    PolicyVersion -->|"has"| PolicyRule
    PolicyRule -->|"addresses"| PolicyFact
    PolicyVersion -->|"may ask"| Approval

    PolicyVersion -.->|"outcome recorded on"| Step
    AuditLog -.->|"actor is a"| Principal
    AuditLog -.->|"acting account is a"| Principal
```

## A rule is one of four types

A `PolicyRule` is a value with a record per `PolicyRuleType`, each holding only what its test needs
([ADR003](../../architecture-decisions/adr003-domain-modeling.md)):

| Type             | Holds                                | Reads as                                                 |
|------------------|--------------------------------------|----------------------------------------------------------|
| `PresenceRule`   | `Present`                            | `Exists` (the fact is given) or `NotExists`              |
| `ComparisonRule` | a `PolicyComparison` and one `Value` | `Equals`, `NotEquals`, or for a number fact an ordering  |
| `MembershipRule` | a list of `Values`, and `Excluded`   | `In` (the fact is one of them) or `NotIn` (none of them) |
| `PatternRule`    | a `Pattern`, `*` for any run of text | `Matches`, for a text fact only                          |

Every type also has the `Fact` it addresses and the `Message` somebody it refuses is told; a condition has no message.
`Operator` is worked out from the type's fields, never stored: it is how a rule reads and what `PolicyFact.Supports`
is asked. A presence rule has no value to ignore, and a set is a list rather than one string split on commas.

A version keeps its rules and its conditions in one JSON column each, every rule stored as its type with what its
constructor takes and read back through it. A rule is a value rather than an entity: it has no identity, it is compared
by everything it says, its message included, and it is always read whole with its version.

## Conditions select, rules require

A version has two lists of the same rule values. Its **conditions** say which intents it applies to; its **rules** say
what it requires of them. A condition that does not hold means the policy has nothing to say about the intent, so no
decision is recorded, as for an intent out of scope. A condition whose fact was not supplied is undecided, like a rule.
Written as a rule instead, "production only" would fail every intent outside production.

## Rules state conditions, never identities

Every rule type rejects a value that is an entity id or an entity reference. This keeps
Governance from becoming the access-control store; the reasoning is in
[ADR006](../../architecture-decisions/adr006-three-layer-authorization.md).

Naming *what* a policy governs is `PolicyScope`'s job. Scope may name entities; rules may not.

## An approval requirement says how many and from where

"A second person from the team agrees to production" is not a rule. It is the version's
`ApprovalRequirement`, a `PolicyApprovalRequirement` value object stored as the version's own columns:

| Field       | Meaning                                                                                             |
|-------------|-----------------------------------------------------------------------------------------------------|
| `Approvers` | How many distinct people agree, from one to five. Never the person who asked for the work.          |
| `Scope`     | `ApproverScope`: `OwningGroupAndAbove` (the default) or `OwningGroup`, relative to the work's owner |

`OwningGroupAndAbove` admits the members of the group that owns the work and of any group above it; `OwningGroup`
admits the owning group's members alone. Within the scope, only people holding `automation:workflows:approve` agree. The
requirement names no principal and no permission
([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)): group membership decides who is in the
scope, and RBAC decides which of them may agree. The policy never needs editing when someone joins or leaves.

An approval is not a fact a rule compares: nobody has agreed when policy is judged. Each `PolicyEvaluation` records
what the version asks for its outcome as `RequiredApprovals` and `ApproverScope`. A warning from a version with no
requirement asks for one person from the default scope. The `EvaluatePolicy` step collects the people
([Automation](../automation/structural-model.md#a-report-has-its-step-types-shape)).

## Facts and operators are closed sets

`PolicyFact` is the vocabulary a rule may address, and `PolicyRuleOperator` the ways a rule reads.
Both are closed.

A guardrail is only worth having if it fires. A rule addressing a fact nothing supplies never fires
while looking configured in a list, which is worse than no guardrail. Closing the set turns that into
an error where the policy is written.

`PolicyFact.Supports` also checks that the operator suits the fact's value type. Comparing text with
`GreaterThan` is not a subtle bug — it is a rule that cannot mean anything.

**A fact whose values are a closed set says so.** `PolicyFact.AllowedValues` reads them from the type that supplies the
fact — `EnvironmentStage`, `LifecycleStage`, `EnvironmentType`, and the work's operation, subject type and tool through
`PolicyFact.ValueOf` — so the set an editor offers is the set the platform produces. A rule's value is held to it and
stored in the spelling it is supplied with (a stage's alias as its value): `environment.stage is production` was
accepted, stored, and never matched the supplied `prod`. A pattern (`Matches`) and an open fact — a repository, a
region — are not held to a set.

**Every declared fact is supplied.** A fact declared ahead of its supplier reads as a guardrail and holds every intent
it covers as undecided, so what a rule might want and nothing supplies yet — a change window, the resolved target, a
configuration inspected at publish — is recorded in the deferred capability register (LEP 0001), not here.

## An unevaluated rule is not a passed rule

`PolicyRule.Evaluate` returns one of three answers. **Indeterminate** means the rule's fact was never
supplied, so the condition has not been checked.

Collapsing that into Satisfied is how a guardrail ends up looking configured while enforcing nothing.
Collapsing it into Violated would block every request that merely did not carry the fact. Only the
caller can decide what to do about an unchecked condition, and it can only decide if the difference
survives.

`PolicyVersion.EvaluateRules` reduces pessimistically. One indeterminate rule makes the whole version
**Undecided** even when every other rule passed, because a policy is a conjunction.

`PolicyVersion.ExternalEvaluatorRef` names an evaluator for a condition the vocabulary cannot express. Nothing consults
it and no editor writes it, so a version naming one is Undecided by construction, and its readiness warns of that.
Returning Allowed instead would turn an unreachable evaluator into a disabled guardrail.

The presence operators are the exception. `Exists` and `NotExists` are precisely the operators a
missing fact answers, so they stay decidable. An empty supplied value is a real value: `Exists`
answers false for it rather than becoming indeterminate.

## A set fact is met by any member

`instance.slot-dimension` is a **set**: every dimension of the slot the intent lands in, each as `key=value`. A rule
holds where any member meets it — `instance.slot-dimension is country=DE` for a slot declaring `region=eu-central-1` and
`country=DE` — and a negated rule (`NotEquals`, `NotIn`) where no member meets what it negates, so "not in Germany" is
not passed by that slot's region. A slot declaring no dimensions supplies an empty set, which decides a rule; work with
no slot supplies nothing, which leaves it Indeterminate. A rule's value is held to the `key=value` form.

The dimensions rather than the slot's name: a name means nothing outside the environment that declares it, while
`country=DE` means the same wherever it is declared — which is what a residency guardrail is about. A scalar fact is a
set of one, so every other rule reads as it did.

## Comparison follows the fact's declared type

A `Number` fact compares as a number. Ordinally `"10"` sorts before `"9"`, so a string comparison
would let a minimum-count rule of 9 pass with 10 — and with 1. The fact declares its `ValueType`
and the rule honours it; a value that cannot be parsed as that type is Indeterminate rather than a
silent false.

`Matches` is glob-style, not a regular expression. Rule values are author-supplied and stored, so
accepting arbitrary regex would put catastrophic backtracking in the evaluation path of every governed
request.

## Enforcement lives on the version

Moving a guardrail to Warn publishes a new version. Downgrading enforcement is one of the most
consequential changes anyone can make, and it leaves an entry in the history rather than a mutated
field.

A version with no rules, no approval requirement, no release queue and no external evaluator is refused at publish:
it would always pass, which is a guardrail that exists and decides nothing. A draft may be that while it is written.

## A on-release version may say how releases queue

`PolicyVersion.ReleaseQueue` — `NewestWins`, `InOrder` or `Alongside` — sets how a destination it covers takes
releases that arrive while another release of the same subject deploys there
([ADR015](../../architecture-decisions/adr015-releases.md)). A setting rather than a rule: it decides nothing about
whether a release may go, only in what order, and only a `OnRelease` version may carry one. Each decision carries
the setting and its policy's `PolicyScope.Specificity`, so of several the narrowest wins; with none, the newest wins.

---

← [Governance — Domain Model](./README.md) · [Domain index](../README.md) · [Governance — Lifecycle](./lifecycle.md) →
