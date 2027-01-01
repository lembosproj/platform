# Governance — Behaviors

## Draft a policy version, and publish it

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Policy
    participant Version as PolicyVersion

    PlatformTeam->>Policy: DraftNewVersion("1.1.0", copyFromVersionId?, description, createdBy)
    Policy->>Version: empty, or everything the version copied from decides — staged, not in force
    loop while still a draft
        PlatformTeam->>Policy: SetDraftEnforcement / SetDraftConditions / SetDraftRules / SetDraftApproval / SetDraftReleaseQueue / SetDraftNotes
        Policy-->>Policy: raise PolicyVersionAmendedDomainEvent(versionTag, contentHash)
    end
    PlatformTeam->>Policy: PublishVersion(versionId) — refused while ReadinessOf(version) withholds anything
    Policy-->>Policy: raise PolicyVersionPublishedDomainEvent(enforcement, phase, rules)
```

A draft exists from its first sheet (ADR017), and each section is saved on its own: what a failure does and when it is
asked, when the version applies, what it requires, who must agree, and how releases queue. A section refuses only what
it owns — a rule naming a fact nothing supplies, or a value its fact is never supplied with. A draft can be renamed and
discarded.

What spans sections is `ReadinessOf`'s. Publishing refuses from it, and the version's `readiness` field shows it:

- A version asking for nothing — no rule, approval, queue or evaluator — would always pass, so it is blocked.
- A release queue means something only on release.
- A row the phase decides before anything is asked never holds there. Decommission is asked only of work that destroys,
  and a release only ever applies (`PolicyPhaseFacts`). So a before-teardown condition `instance.operation is apply`
  would apply the version to nothing, and the same row as a rule would fail everything.
- A version naming an external evaluator gets a caution: the evaluator is never consulted.

`PublishNewVersion`, for a caller holding the whole version, is held to the same reading.

The published event carries the enforcement mode, the phase, and the rendered rules, so an auditor reading the trail
sees the guardrail rather than a pointer to it.

## Evaluate policies against an intent

```mermaid
sequenceDiagram
    participant Check as InstancePolicyCheck
    participant Evaluator as IPolicyEvaluator
    participant Policies as IPolicyRepository
    participant Policy
    participant Version as PolicyVersion

    Check->>Check: the target and the facts, from the work
    Check->>Evaluator: EvaluateAsync(target, phase, facts)
    Evaluator->>Policies: GetActiveForPhaseAsync(phase)
    loop each candidate
        Evaluator->>Policy: Evaluate(target, phase, facts)
        alt does not apply (scope, phase, suspended, no published version)
            Policy-->>Evaluator: null — not recorded
        else applies
            Policy->>Version: EvaluateRules(facts)
            Version-->>Policy: outcome + findings
            Policy-->>Evaluator: PolicyDecision(policyVersionId, outcome, findings)
        end
    end
    Evaluator-->>Check: PolicyVerdict
    Check->>Check: refuse the request, or record the verdicts on the policy step
```

A policy that does not apply returns **null**, not an Allowed decision. Manufacturing a decision for a
policy that was never consulted would make the record claim it was. `Policy.AppliesTo` checks scope
and phase together, on the aggregate rather than in a repository query, so "does this policy apply"
has one definition.

Every decision carries `PolicyVersionId`, which is what makes "what was actually enforced on this
intent" answerable after the policy has been edited.

A verdict blocks on **Denied or Undecided**, and the refusal says which. "Was violated" and "could not
be evaluated" call for different fixes, and conflating them sends someone looking for a rule breach
that never happened.

Warn and Audit findings are recorded and logged without blocking, so a rule can be observed against
real traffic before it refuses work.

## Which intents are governed

Work at an instance is what policy governs, and the work asks it, not the request pipeline. `InstancePolicyCheck`
evaluates it when the work is asked for and at each policy step after a plan (ADR012), however the work was asked
for: from the Portal, by a trigger or by a release that never passes through the pipeline. Policy is a conjunction
over facts, so it judges only what can say something true about itself, and the work can.

`InstancePolicyCheck` supplies every declared fact, gathered from the work rather than from the caller
([every declared fact is supplied](./structural-model.md#facts-and-operators-are-closed-sets)).

It supplies what the work is (`instance.operation`, `instance.type`, `instance.tool`, `instance.is-rollback`), the
environment's stage and type, the dimensions of the slot it works in, the component's lifecycle, and the signature, SBOM
status and source repository of the build it deploys.

There is deliberately no `deployment.strategy`. How a new version replaces the old inside a target is a blueprint
parameter rather than a platform primitive, so the platform holds no vocabulary a rule could address.

Two details in it are load-bearing:

- **The target is the component or the resource, not the workload instance.** Policies are scoped to the things a
  platform team reasons about, so scoping against a workload instance id would make every scope
  unmatchable. Work on an environment's level is matched against the environment.
- **Artifact facts come from the build the work deploys, not the one currently running.** A release switching to an
  unsigned build has to be judged on the build it would deploy.

`instance.is-rollback`, read from a release step group, is
what lets a guardrail say "forward deployments to production must be signed" and mean it. Without it a
rollback and a fresh deployment of an older artifact are indistinguishable, so a rule written for one
fires on both, and the guardrail protecting production stands in the way of the incident response.

Its slot dimension comes from the environment's own record of the slot rather than from the request,
because a caller able to assert it could route around a per-country rule.

It gathers every fact it can rather than only the ones a rule is expected to use. A fact omitted makes any rule
addressing it Indeterminate, which blocks the work.

**Read before a release, a policy says what it will ask.** A version's release path is read before any release
carries a build, so `Policy.AsksOf` takes the facts known and the facts still to come: a rule or condition on a fact
still to come is returned rather than decided (`PolicyAsks.Checks`, `Conditions`), with who has to agree when a check
fails (`IfCheckFails`, null where it refuses), and every other rule is decided as `Evaluate` decides it — which is
`AsksOf` with nothing to come. A presence rule on a fact still to come waits for it too: read as absent, it would
decide a build nobody has made.

## A live gate and a frozen record are different things

The check at request is the **gate**. It decides whether the work is made at all, so a refused deployment leaves no
half-formed record behind. It is evaluated against today's policies and produces nothing durable.

`PolicyEvaluation`, the list an `EvaluatePolicy` step's report carries, is the **record**: what a plan or a release's
entry gate found, pinned to the exact `PolicyVersion` that produced each verdict. It answers "what was actually
enforced on this deploy" months later.

The record is built from the version rather than from the caller. `PolicyEvaluation.For(policy,
version, …)` reads the phase, the enforcement mode, and the rule summary off the version, and the wire
contract carries only the version id and the verdict. A caller able to supply the enforcement mode
could record a `Fail` as `Audit`, and the history would then claim the deployment was never gated on
something that blocked it.

## Seeded guardrails

`BuiltInPolicies` declares four guardrails with well-known ids so they can be referenced across
services. The Orchestrator seeds them at startup, owned by the built-in `Platform` group.

`PolicySeedDefinition.Materialize` creates the aggregate and publishes its initial version in one call,
so a seeder cannot leave behind a policy that exists, looks configured, and decides nothing. They are
written once rather than reconciled on every start, because tightening a built-in guardrail is meant
to be a versioned act an operator performs.

| Seeded                             | Phase          | Enforcement | Why                                                                                                                                                                                               |
|------------------------------------|----------------|-------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `lembos/production-release-guard`  | BeforeDeploy   | Enforce     | A production build or deploy needs a second person to agree to its plan                                                                                                                           |
| `lembos/production-teardown-guard` | BeforeTeardown | Enforce     | Tearing down production needs two approvals                                                                                                                                                       |
| `lembos/resource-teardown-guard`   | BeforeTeardown | Enforce     | Tearing down a resource takes its data with it, wherever it is, so a second person agrees to every one                                                                                            |
| `lembos/signed-artifact-guard`     | BeforeDeploy   | **Warn**    | Signing is a capability an organization adopts over time; a new platform that hard-blocked every unsigned artifact would be unusable on day one, so tightening this is a deliberate versioned act |

The three guards that ask for people take the default scope, and so does the signed-artifact guard's warning, which
asks for one person: members of the group that owns the work, or of a group above it, who hold
`automation:workflows:approve`. Narrowing one to the owning group alone is publishing a new version of it.

Two things that look like guardrails belong to [Delivery](../delivery/README.md):

- The built-in placement floor `lembos/default-placement` is a `PlacementRule`. It answers where work may go rather
  than whether it should happen.
- A rule such as "production runs only on targets advertising `hardened-runtime` and `backup-enabled`", as the sample
  data sets it, is a target requirement on the production `EnvironmentVersion`. It states capabilities rather than
  naming targets, and it is read once, when the environment is realised.

## AuditLog

Every domain event is persisted as an `AuditLog` entry, in the same transaction as the change it records, whether or
not anything else reacts to it.

Progress is the exception. An event marked `IProgressEvent` records a machine working through what somebody already
asked for: a group reached or ended, a step started, completed, skipped, interrupted or cancelled, a step's transcript
removed. It is announced and read by the trigger map like any other event, but writes no entry. The group execution
keeps the progress itself, so its trail says what was asked, what was decided and how it ended. `ProgressEventsTests`
pins the list.

An entry carries:

- **What happened, as a sentence**: `Description`, the event's own `Describe()` — `Renamed from payments to
  payments-gateway`, `Promotion to prod approved: every approval it waited for is in`. Written once, when the entry
  is, and never recomputed: an entry is evidence, and says what was said then in the words of then, where a payload
  read back later may be of a type renamed since. The wording rules are in the
  [code conventions](../../code-conventions.md#an-event-says-what-happened).
- **What the entity was called**: `EntityName`, the aggregate's name as the commit leaves it — or, for a slot or an
  artifact, the name the event carries — so the log still names a component after it is renamed or archived. Null
  for an entity with no name, a group execution.
- **The event, its facts and its type**: the kebab-case event name, the event's own fields as JSON, and its CLR type
  name, so the payload can be deserialized back into the concrete event later. Enums in the JSON are written by
  name, never by number, so renumbering an enum cannot change what an old entry says.
- **Who, when, and with what**: the principal that made the request, the service account that made it for them if one
  did, the timestamp, and the correlation id every
  entry from one request shares.

`AuditLog` and its repository sit outside the `IRepository<T> where T : IAggregateRoot` constraint. An
audit entry is not an aggregate: nothing mutates it, and it is written by infrastructure reacting to events
rather than by a command loading a root. The one thing done to an entry after it is written is retention
removing it.

### Retention

What is kept, the per-entity floor, the types left out of it and the batch sizes are in
[platform configuration](../../platform-configuration.md#audit-retention). The domain holds the rules
(`AuditLog.IsKeptByFloor`, `AuditLog.FloorExempt`): `AuditLog.RemovePastRetention` refuses a batch whole if any entry
in it is not older than the cutoff — one recorded exactly at it is kept — or is among its entity's newest.

Each batch leaves one entry of its own, `audit-entries-removed`, under the trail's own id (`AuditLog.TrailId`), saying
how many went and the cutoff they went under, so the trail says where it now starts. It is raised on the newest entry
of the batch, because the trail has no aggregate. A batch sent again finds its entries gone, removes nothing and
records nothing.

The Worker's `audit-retention` schedule drives it as the Execution Agent, under `internal:retention:audit-log`, which no
person holds. With retention at zero no schedule is registered.

An entity's first entry is not special. Retention removes the entry that recorded an entity's creation like any
other; who created it and when stay on the entity's own audit fields, which the entry never replaced.

### The actor is a Principal, and its type is reported

`AuditLog.Actor` points at `Principal`, not `User`. The platform's own background work, integrations,
and agents all write, and a trail that could only name people would omit exactly the actors whose
actions are least expected.

It is the principal that made the request, not the aggregate's last modifier: the unit-of-work behaviour holds
`IAuditActor` for the commit. A group execution is stamped with whoever requested its work on every transition, so
naming the stamp would say the requester recorded the plan and the ending the Execution Agent reported. Work committed
outside a request — seeding — falls back to the aggregate's own audit fields, and retention's record of a batch names
the account that swept it.

A delegated request has two principals. The actor is the person, and `AuditLog.ActingAccount` is the service account that
made the change for them, such as the AI Agent Runner
([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)). It is null where the actor made the change
themselves. The Portal shows it under the actor: "Ana, through AI Agent Runner".

Every read reports the actor's **type** alongside its name (`ActorDto.Type`: `User` or
`ServiceAccount`). That is carried rather than inferred: a service account can be named anything an
administrator types, so "was this a person or an integration" is not answerable from a display string
— and it is the first question asked when a change looks wrong. `ListAuditLogQuery` can filter on it.

Both foreign keys are `Restrict`, so a principal that authored anything cannot be deleted out from
under its trail. Archiving is the supported way to retire one, and an archived principal's entries
still resolve to a name and a type.

## Domain event catalog

Every Governance event is audit-only. `WorkflowTriggerMap.For` decides which events start work (see ADR007), and it
maps none of these: suspending a policy stops its evaluation through `EffectiveVersion`. The work already waiting for
its approvals is released in the same command (`SuspendPolicy`, `ArchivePolicy`), not through an event.

| Event                                   | Trigger                                                                     |
|-----------------------------------------|-----------------------------------------------------------------------------|
| `PolicyCreatedDomainEvent`              | constructor                                                                 |
| `PolicyRenamedDomainEvent`              | `Rename`                                                                    |
| `PolicyDescriptionChangedDomainEvent`   | `UpdateDescription`                                                         |
| `PolicyCategoryChangedDomainEvent`      | `ChangeCategory`                                                            |
| `PolicyScopeChangedDomainEvent`         | `UpdateScope`                                                               |
| `PolicyVersionPublishedDomainEvent`     | `PublishNewVersion` / `PublishVersion`                                      |
| `PolicyVersionStatusChangedDomainEvent` | `DeprecateVersion` / `WithdrawVersion` / `ReactivateVersion`, and `Archive` |
| `PolicyVersionAmendedDomainEvent`       | a draft's section, or its tag                                               |
| `PolicyVersionDiscardedDomainEvent`     | `DiscardDraftVersion`                                                       |
| `PolicySuspendedDomainEvent`            | `Suspend`                                                                   |
| `PolicyResumedDomainEvent`              | `Resume`                                                                    |
| `PolicyArchivedDomainEvent`             | `Archive`                                                                   |
| `PolicyRestoredDomainEvent`             | `Restore`                                                                   |
| `AuditEntriesRemovedDomainEvent`        | `AuditLog.RemovePastRetention`                                              |

---

← [Governance — Lifecycle](./lifecycle.md) · [Domain index](../README.md) · [Organization — Domain Model](../organization/README.md) →
