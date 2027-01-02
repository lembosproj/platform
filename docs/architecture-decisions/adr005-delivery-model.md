---
id: adr-005
title: "ADR005: The Delivery Model"
# prettier-ignore
description: Architecture Decision Record (ADR) for how Lembos records what should run and where — the four-phase model shared by software and environments, the spec version as the delivery decision, placement intent versus admission, slots, and drift.
---

## Context

A control plane holds a statement of what should be true and makes reality match it. Both sides have to
be recorded separately: without a desired state there is nothing to converge on, and without an observed
state there is no way to know whether convergence happened. The gap between them — drift — is the
platform's actual workload.

Several forces shape where that machinery attaches.

**An environment is provisioned infrastructure, not a label.** It has a substrate — an
account's landing zone, a cluster, a namespace — that something has to create, parameterise and keep
correct. As a row of metadata it belongs to no aggregate, so there is nothing to pin, publish, review or
converge on when it changes.

**Where a workload may go and where it wants to go have different owners.** Whether a workload *may*
occupy an environment is a platform judgement — residency, tenancy, capacity — and a standing fact a
machine checks. Where it *wants* to run, and in how many places, is the developer's and changes with
their application. One field cannot be owned by two parties.

**Multiplicity belongs inside one environment.** One environment per country would remove promotion
into a stage as a single act, remove a single answer to "what is running in production", and make
geographic rollout impossible, because an order across slots exists only inside one environment.

**A frozen declaration must not grow.** Anything stored as a rule to be evaluated later — "every slot",
"singleton" — means more tomorrow than when it was published, with no author and no diff.

**Progressive delivery is two problems.** Replacing a version gradually inside one target needs machinery
in the target (a mesh, a rollout controller), which is a property of the blueprint. Progressing across
environments — this region, then those — is something no single apply can see, so only the control
plane can sequence it.

---

## Decision

### Both layers follow the same four phases

| Phase                 | Software (components and resources)    | Environments                                                |
|-----------------------|----------------------------------------|-------------------------------------------------------------|
| 1. Abstract package   | `Blueprint` (Component, Resource)      | `Blueprint` (Environment)                                   |
| 2. Declarative intent | `InstanceSpec` → `InstanceSpecVersion` | `Environment` → `EnvironmentVersion`                        |
| 3. Admission / target | `PlacementRule`                        | `ExecutionTarget` ([ADR011](./adr011-execution-targets.md)) |
| 4. Observed reality   | `WorkloadInstance`                     | `SlotInstance`                                              |

The symmetry is the decision. Every property the software layer gets from the split — a pinned
declaration, a published version with an audit trail, drift as a first-class fact, a lifecycle
independent of health — the environment layer gets the same way.

A **workload** is what lands in an environment: a component or a resource. Its blueprint is a workload's
(`WorkloadBlueprint`), built as one where it is placed; an environment's is an `EnvironmentBlueprint`, built at
the levels below. Each is a class of its own ([ADR003](./adr003-domain-modeling.md)), so neither is asked a question
only the other answers.

### The spec version is the delivery decision

`InstanceSpec` is the developer-owned, versioned declaration for one component or one resource
(`InstanceSpecType`). A published `InstanceSpecVersion` carries, as one reviewable unit:

- the **input values** it supplies for the properties its blueprint gives the spec side
  ([ADR014](./adr014-input-provenance.md));
- the **blueprint version** it runs everywhere it lands, which is also the schema its values are checked
  against — the spec pins the blueprint, and the blueprint pins the chart;
- its **placement intent** — per environment, the exact slot names it occupies and the
  `InputOverrides` that apply there;
- its **release graph** ([ADR015](./adr015-releases.md));
- for a resource, its **retention policy**.

One publish, one diff, one thing to approve. It is drafted a section at a time where it is read
([ADR017](./adr017-portal-page-conventions.md)); a spec kept as a file beside the code is deferred.

**One blueprint version, for both questions.** A version checked against one schema and run on another
could carry a value legal under the first and illegal under the second, and nothing would notice until a
deployment. So a spec version names one blueprint version and runs it everywhere: publishing it moves every
placement it makes onto that version, and holding an environment back is releasing an older spec version
there, not a second field saying so.

### Intent stores names, never rules

A placement intent entry names an environment and the slots in it, one workload instance per slot.
"Singleton", "every slot" and "every staging environment" are actions in the editor that *write* names;
none of them is stored. Names are checked against the effective environment version at publish, and a
slot added later is suggested to the next version's author rather than picked up silently.

A spec may name environments and slots. It may not name **where it is built** — a cluster, an execution target,
a concrete size. The platform decides what intent becomes.

### Admission is a rule; the rule admits and does not place

`PlacementRule` answers whether a workload may go somewhere. It carries a workload selector (business
domain, system, subject, owner, blueprint type), an environment selector (environment, stage, type) and an
`Allow`/`Deny` mode. The winning rule is the **single most specific match**, never the union; workload
specificity outranks environment specificity, and priority only breaks ties.

The seeded floor admits anything anywhere. **Silence admits**, because a platform where every placement
had to be granted first could deploy nothing until somebody wrote a rule they had no way to know was
required. A refusal therefore always has a rule with a name behind it.

A rule may carry a ceiling, `AllowedSlots`: concrete `(environment, slot)` pairs an admitted workload may
occupy. Empty restricts nothing. A version naming an unlisted slot is refused at publish; a rule that
narrows later clamps what resolves, and the clamp is reported.

`DeliveryResolver` computes the intersection:

```text
intent (environment → slots) ∩ admission → minus slots not accepting work
  → clamped to AllowedSlots → (environment, slot) cells, with refusals and clamps reported
```

So *wanted, and refused by a named rule* is a statable fact.

### A placement is made when something is deployed

Publishing a spec version places nothing. A rollout into a slot creates the workload instance if there is
none and repoints it to the version in force if there is — through the same delivery plan, so an
environment the version does not want, or a rule refuses, is refused at the rollout with the plan's
reason. A placement therefore exists where something has been deployed and nowhere else, and a new
version takes effect at the next rollout of each place.

**A placement is ended the same way, by the release that carries a version no longer naming its place.** Where the
version leaves an environment, the placement goes as the release starts. Where the version only moves within an
environment, the old slot goes after the release deploys to the version's other slots there, and before the release
leaves the environment. So a move never takes the old slot away before the new one stands, and the next environment is
entered only once the old slot is gone. Each departure is a teardown step group of the release's own, behind the
environment's entry gate, held where a deploy there would be, and asked for once. A draft says what it leaves before it
is published. A resource goes only as its retention allows, and never from under a component still standing beside it
that depends on it; what stays is said on the release. Applying a plan never removes anything, and a version with no
placement intent leaves nothing.

**A resource's spec drives its provisioning.** A resource has no build, so what its placement asks for is the
infrastructure itself. Applying a resource's spec version places it where its intent wants it — the same plan,
the same rules — and makes one provision workflow for every new, repointed or not-yet-built placement that needs
work ([ADR012](./adr012-workflows.md)). The blueprint version a placement takes is the one its spec version names;
walking the spec version's graph takes the same one. That work is governed as any other: planned, and held wherever
policy holds an apply. A version that declares a path is provisioned stop by stop along it instead — applying it only
places it — so what each stop's on-release policies ask is not walked past.

### An Environment is versioned intent, divided into slots

`Environment` holds identity — name, stage, type, owning platform group. Everything decidable lives on
the `EnvironmentVersion`: the environment blueprint version it is built from, its execution target, its
**slots**, the outputs it declares, and its input values.

A **slot** is a named subdivision of one environment — a region, a country, a shard. It is a value object
on the version, **its name is its identity and is immutable once published**, and every record that joins
on a slot carries `(environment, slot name)`. A rename is "add the new slot, drain the old one". A slot has
dimensions, input values and output overrides, and the slots it **depends on**. Each declared slot has a
`SlotInstance`, made when the version that adds it is published, and the instance holds the slot's **state**:

| State         | Meaning                                                                                                                                                                |
|---------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Schedulable` | New placements may land here.                                                                                                                                          |
| `Cordoned`    | Nothing new lands; what stands stays and is kept current.                                                                                                              |
| `Draining`    | What stands has to leave: nothing new is released there, and the slot drain plan says what that takes. May carry a deadline — a notice to the owners, never a removal. |

The words are Kubernetes', as a node is cordoned and drained: the people who act on a slot already use them.
**The state is the instance's, not the version's.** Cordoning, uncordoning and draining build nothing, so they are
acts on the slot's instance, with an optional reason and an audit entry. They publish no version, and so start no
release, as every publish does. Kubernetes keeps a cordon on the node for the same reason, not in a manifest.

A draining slot is enforced on the owners of what stands there rather than acted on for them. A release of a spec
version naming the slot is refused, and such a draft is blocked at publish, each saying to publish a version without
the slot and tear the placement down. Every such placement is listed on its subject's pages and the overview, as
overdue once the deadline has passed. Draining is a workflow that holds the slot while it waits (see below), so a
draining slot is made schedulable again by cancelling it, and is never cordoned. A slot may be dropped only once its
instance drains or is torn down and nothing stands in it, and an environment keeps one schedulable slot. A torn-down
slot brought back is schedulable again.

**A slot names the slots it depends on**, and is rolled out after them. With none, slots run in parallel, so an
environment that wants a canary says so on the slots that come after it. The order is the environment's, decided once
by whoever knows its traffic, so a release, the environment's own provision and every page read it the same way
(`SlotOrder`). A spec version may set its own rounds for a stage instead, and its releases follow those
([ADR015](./adr015-releases.md)). Listed, the slots read in **rounds**: first the slots that depend on nothing, then
each slot in the round after the latest round holding a slot it depends on. A slot may depend only on slots its
version declares, and never in a cycle. Renaming a slot carries the slots depending on it, and removing one drops it
from theirs. A slot depending on one a release does not deploy to — draining, or not where a spec placed itself —
waits for what that one waits for.

"Depends on" means what it means in the workflow graph ([ADR012](./adr012-workflows.md)): a slot is entered only once
what it depends on is reached. It never means one slot needs another's infrastructure or outputs. The order governs a
release's deploys in the environment and the environment's own provisioning. A deploy asked for one slot by hand
ignores it.

### An environment blueprint builds two levels

An environment blueprint version builds at two **levels** (`EnvironmentLevel`). Its **foundation** is the landing
zone, built once per environment by the version's own tool. An optional inline slot tool builds its **slot level**,
once per slot on top of the foundation. With none, the foundation serves every slot. Because it is built once for all
of them, the foundation reads nothing about any one slot — not `environment.slot.name`, not a slot's dimensions — and
its inputs are the environment version's to answer: a landing zone named after a slot, or built in one slot's region,
would depend on which slot its work happened to start from. The landing zone therefore cannot vary by region; a slot's
region stays a dimension that what runs in it reads. The environment's blueprint version
(`EnvironmentVersion.BlueprintVersionRef`) is the one blueprint version for both. What a level builds may include execution
targets that work is then deployed into ([ADR011](./adr011-execution-targets.md)).

Only an environment blueprint's version has levels, and everything it says per level — an input, an output, a
generated target — names one. A workload's version is built as one, with no level: its rows name none, and one written
with a level is refused, since there is nothing for the level to mean.

### Desired and observed, on both layers

**Instances are one family**, divided as blueprints are. A `WorkloadInstance` is a component or a resource placed in
a slot, keyed `(subject × environment × slot)`. An `EnvironmentInstance` is a built level of the environment's
blueprint: one foundation per environment, and one `SlotInstance` per slot, keyed `(environment × slot)`. Each type
states its own rules, so nothing switches on a type to find them. One table holds them all, so "what stands here" is
one question of one table. Workload instances are read and written by the teams placing them, and environment
instances by the platform team that owns the environment, under two permissions and two entity types.

Each holds `Desired` — every pin that decides what should run — and `Observed` — what the execution plane last
reported, plus health.

**Out of date and drifted are two questions, and health is part of neither.** A component's or a resource's instance is
**out of date** (`isOutOfDate`) when what runs is not what it is asked to run with: its versions — `Desired != Observed`,
a release under way or one that did not finish — or its **inputs**. Its deployment records the values its module was
applied with, and the instance's page compares them, input by input, with the values a new deploy would work out now: a
dependency's outputs or an environment's values change without a new version of the instance. Working the inputs out
reads several things, so they are answered for one instance at a time (`drift`); a list compares the versions alone. An
out-of-date instance is what Lembos applied, and a deploy would change it: it is information, never a warning.

An instance has **drifted** (`hasDrifted`) when what stands was changed outside Lembos — by hand against the cloud or the
cluster — which changes no version and no input. An instance running exactly the right versions while unhealthy has an
operational problem, and counting it as either would send a reconciler to redeploy correct code. An instance nothing has
reported on is a third state, not a clean bill of health.

**The server says what stands at a placement, in one word** (`standing`), so every page and the CLI say it alike: being
created, updated, torn down or checked while work holds it (ADR012's lease), with that run; a teardown that stopped
before it finished, with that run, which the instance offers to retry or to keep; torn down, or not built yet,
where nothing stands; partly built, with that run, where no build ever finished but the last one stopped after it began
to apply, so part of it stands and its state records what; and otherwise drifted, out of date, unobserved or current, in
that order. A torn-down placement is never "no drift", one being built is never read as what it was before its run, and
one a failed apply left part-made is never "nothing stands". An environment's foundation and slots have a `standing` by
the same rules, without drift.

**One query gives an overview of a component or a resource** (`componentOverview`, `resourceOverview`): what it is, its
owner, everywhere it is placed with what runs there and its standing in the same words, and its five newest pieces of
work. An AI agent or a script reads one answer rather than joining several lists. The list of placements is complete and
has no pages: if a place is not in it, the entity does not run there. Each part is read under its own permission.

**What Lembos installs carries its own mark**, so anything watching a cluster or an account finds it without asking:
the instance's id and its type (`component`, `resource`, `foundation` or `slot`). Every object a chart's release
installs carries the labels `lembos.dev/instance` and `lembos.dev/instance-type`, and every AWS resource a module makes
the tags `lembos:instance` and `lembos:instance-type`. Google's label keys and some Azure tags take no `:`, so every
Google resource carries the labels `lembos-instance` and `lembos-instance-type`, and so does every Azure resource
`azapi` makes, as tags, unless it sets tags of its own. `azurerm` has no tags for every resource, so the marks reach
what it makes only through its module: the platform hands them over as `instance.marks`, a map of those two tags, and
the module merges it into each resource's tags. This is the one place a module is asked for something, because no
provider setting can do it. A blueprint whose module needs `azurerm` and reads no `instance.marks` is published with a
caution saying what it makes will carry no mark; it is not refused, since a module written before the marks were offered
must stay publishable. Neither mark changes while the instance stands, so the marks never
change an object at a deploy; everything else — the subject, the environment, the slot, what was applied — the
Orchestrator answers by the id. The marks are only on each object's own labels: never in a selector, which cannot
change, nor in a pod template, which would restart every workload the first time they appeared. A mark whose value
changed at each deploy would restart every pod at every spec version, so none does. The Worker stamps them (ADR012), so
no chart or module author is asked for anything, except an `azurerm` module's author, as above.

Only the tool can say what changed outside it, so a **drift check** asks it, and changes nothing. ADR012 runs the check
as a workflow; what counts as drift is decided here:

- **For a module**, a refresh-only plan, whose `resource_drift` names each resource changed or gone since the last
  apply. The report shows what Terraform's own output shows: each resource, the attributes that changed, and their
  values in the state and as found, and every other resource it read as unchanged. A value Terraform marks sensitive
  is never kept; the report says only that it changed. A resource the latest deployment left that the state no longer
  records is drift too, reported as outside the state: the tool would make it a second time. The two lists are compared
  only where both are whole and no apply or destroy has started since that deployment, so a resource taken away on
  purpose is never reported. What Lembos never made there is not looked for.
- **For a chart**, each object its release installed, as Argo CD's server-side diff finds drift: the release's own
  manifest applied as a dry run, as Helm's field manager and forced, against the object as it stands. Any field the
  chart sets that differs is drift, whoever changed it — a `kubectl edit`, a `kubectl scale` or a controller — as in
  Argo CD by default. An object no longer there is gone. An object the release does not install, but that is marked as
  the instance's or carries the release's own marks, is extra. The status, the server's own bookkeeping and the
  annotations every apply writes are left out. A Secret's values are never kept.

**A blueprint version says what its tool does not hold**, so a change something else is meant to make is not drift: an
autoscaler's replicas or desired capacity, a field a webhook rewrites, the tags a provider's default tags fill. Each
tool's rules are in its own words. A chart's rule names a Kubernetes kind, one object of it or every one, and fields as
JSON pointers (`ObjectDriftIgnore`, as Argo CD's `ignoreDifferences`). A module's rule names a resource type, one
resource by its address or every one, and attributes as `lifecycle { ignore_changes }` writes them
(`ResourceDriftIgnore`), because a blueprint applies a module it does not own and cannot add an `ignore_changes` of its
own. An address written without a key covers each instance of it, as `-target` does. What a rule leaves out is **shown
and not counted**: it is compared on neither side, kept on both, and named with its rule, so a reader sees what moved
and why it is not drift. A resource whose only changes are left out reads as unchanged, and is not in the finding's
fingerprint, so nobody is told of it. Beside the rules, a module's **read-only attributes** are left out the same way,
said as read only rather than with a rule: those its provider's schema marks computed and neither optional nor required,
such as a database's `latest_restorable_time`, which moves on its own. No configuration can set one, so no apply would
change it back, and it is not drift whatever module holds it. The Worker reads them from `providers schema -json`, once
per set of providers it has locked. Nothing else is left out without a rule: an attribute that only moved between null
and an empty list is drift, as Terraform reports it, until a version says it is not.

The instance keeps the latest check's finding (`DriftFinding`: the deployment it checked, the check, when, how many
resources, and a fingerprint of what it found). It reads drifted while that finding still describes what stands: a new
deployment puts back what the tool built, so a finding about an earlier one says nothing. So `hasDrifted` on a list is
that finding, recorded rather than worked out. A check reads what stands, so recording it moves when the instance was
last observed; it reads no health, so when it was last healthy stays.

A check is asked for by a person from the instance's page, or by the **drift sweep**, which checks every live placement
again once its latest check is older than an interval the operator sets. The Orchestrator decides what is due, and the
Worker's sweep, running as the Drift Reconciler, starts the same check a person asks for. The default interval finds a
change made by hand the same working day, at the cost of a few reads a day of each placement's cloud account or
cluster, which change nothing. Each sweep starts a bounded number of checks, so a first sweep over many placements
spreads over several hours rather than queueing them all behind the tools' slots. The interval, the sweep's period and
its bound are in [Drift checks](../platform-configuration.md#drift-checks).

Drift found **tells the placement's owners** — the nearest people who can deploy there, and so put it back — and raises
a webhook, **once for each finding**. The fingerprint says whether two checks found the same drift: each resource
changed, deleted, extra or no longer in the state, and the names of what changed in it, never their values, since a computed attribute changes
on every refresh. Different drift is told again; the same drift found by every scheduled check is not. A check that
finds nothing, a deployment over what drifted, or the placement leaving settles what was told. Nothing acts on drift by
itself: putting it back is a deployment, which a person asks for by redeploying the version in force
([ADR012](./adr012-workflows.md#one-next-step-for-work-that-ended-short)), or a release brings.

**Drift checks are kept as long as they say something.** Almost every scheduled check finds what the one before it
found, so an instance keeps only its latest few checks, each check that told of drift (which a notification, a webhook
and the audit trail link to), and the check behind its current finding. Every other check that has ended is removed,
with its attempts, steps and transcripts, and the Orchestrator refuses to remove anything it keeps. A check's own audit
entries stay, so a link to a removed check says it was removed and why, rather than that it was never there.

For environments, each level is its own instance and carries its own **build signature** — a hash of exactly the
inputs its tool reads — on both sides, and whether it is out of date compares signatures rather than whole versions. A
landing zone out of date puts the foundation out of date, never every slot with it; a change to one slot puts that
slot out of date; a declaration no level reads changes nothing. A level has no drift check, so it is out of date or up
to date, never drifted. The slots a slot depends on are not in the signature, and its state is not on the version at
all. A slot that builds nothing of its own stands when its foundation does. Asking for a slot re-pins it and its foundation to the effective version and plans
the first level whose signature is behind.

**What stands is the instance's to say.** Every instance holds a `Deployment` for what a completed apply left there:
what made it, what it was built from, what it published, and how it stopped standing — replaced, rolled back or
decommissioned — and by what. It keeps a bounded number of them, the standing one among them. Bindings read a
dependency's outputs from its instance's deployment, a slot is given its foundation's outputs from the foundation's, a
teardown destroys what stands with what it was built from, and work that would keep its Terraform state elsewhere is
refused against it. None of them asks which act made it. "Build" is not the word: a build is a component's artifact,
which a deployment may carry.

**Only a run records what an instance published.** Nobody writes a value by hand, so what a consumer reads is what
stands. A sensitive value never leaves the Orchestrator: it is kept in the deployment for the bindings that read it,
and left out of what a page is sent. An output a tool cannot report is read another way on its version — a template, a
reference, a value the environment declares. A module's output block declares no type, so the deployment keeps the type
Terraform reported beside each value (`OutputTypes`), translated to JSON Schema as a variable's type is, and a later
draft's import offers it ([ADR018](./adr018-connection-checks-and-source-access.md)). The version an apply was made
from is published, and never changes because of what the apply found.

### Configuration is part of the delivery decision

A component's configuration is input values on its spec version — Common, then each environment's, then each
slot's — so it is checked, versioned and released with everything else the spec version says, and rolls back
with it. There is no configuration aggregate revisioned beside the spec; what differs per destination is an
output the environment declares, and a secret is a pointer into a vault
([ADR014](./adr014-input-provenance.md)).

### Resources declare retention

Stopping a component stops pods; taking away a resource takes away data. `RetentionPolicy` on a resource's
spec version governs what may be done to an instance intent stopped naming: deletion protection (on by
default), a grace period, and whether a snapshot must complete first.

It is enforced where a resource's teardown is asked for — by a person, or by the release of a version that
no longer names the place — and read from the spec version that placed it, or deletion protection for one
nothing placed. A protected instance is refused, and a release keeps it and says so; a grace becomes the
teardown's first step, which waits it out before anything runs and can be cancelled outright, and which a person who
may tear the placement down may skip with a reason. A placement where nothing ever stood has no grace, since there is
nothing to lose. A snapshot-first
retention is refused unless the blueprint reads `retention.snapshotBeforeDestroy`, so the snapshot is the
blueprint's to take. A resource a component still standing in the same slot depends on is refused too.

The snapshot rule is checked at publish as well, by the same rule on the blueprint version
(`BlueprintVersion.ReadsSnapshotBeforeDestroy`): a spec version asking for a snapshot its blueprint version cannot take
is not ready, under Retention, and is not published. Let through, its placements could never be torn down, and a
drain waiting on one would never end.

### Every subject is taken away by a teardown workflow

A component's placement is taken away by a teardown that uninstalls it, and a resource's by one that destroys it as
its retention allows. A person asks for it, or a release whose version no longer names the place makes a teardown step
group for it ([ADR015](./adr015-releases.md)). Each placement reads `TearingDown` from the request, and
`TornDown`, with what it built decommissioned and any target it generated removed, once the teardown's
`decommission` step ends it ([ADR012](./adr012-workflows.md)). A teardown cancelled or rejected before its destroy
starts keeps the placement; after that, it stays `TearingDown` and a retry goes on.

**A slot is emptied by a drain**, a workflow that waits for what stands there to leave and then, unless the slot is
kept, destroys the slot level and ends the slot. Nothing cascades: workloads are their owners' to move, from the slot's
drain plan or by a version that no longer names the slot, and the drain waits for them. A slot's teardown never takes
the foundation. **An environment's teardown** drains every slot, destroys each slot's level once it is empty, and then
the foundation. A drain or teardown cancelled or rejected before a destroy starts makes the slot schedulable again; one
that completes clears the slot's drain. A torn-down slot is brought back by an explicit act from the version in force:
its Recreate, or, for a torn-down environment, Rebuild or Publish and rebuild ([ADR012](./adr012-workflows.md)).

### Artifacts carry provenance

`Artifact` is identified by content digest, with repository, commit, build reference, and optional
signature and SBOM. The digest is the identity because tags move, and the claim worth making is that the
bytes promoted to production are the bytes that passed staging.

### Rollout mechanics belong to the blueprint

How a new version replaces the old **inside one instance** — traffic weights, analysis windows — is a
blueprint parameter, because whether that machinery exists is a property of the blueprint and the target. The
platform asserts no rollout vocabulary it cannot implement. Sequencing **across instances** is the release
graph ([ADR015](./adr015-releases.md)).

---

## Consequences

### Positive

- Drift is a first-class, queryable fact on both layers, and only what changed drifts.
- A published spec version is a complete delivery decision: one diff, one approval, one rollback.
- A frozen version resolves to the same places tomorrow; the estate changing makes a list visibly out of
  date rather than quietly larger.
- Admission is enforced where instances are created, and a refusal names its rule.
- Two systems with different multiplicity share one production environment, each stating its own needs.
- An environment is upgraded and torn down as published, audited, reversible acts; a slot is cordoned and
  drained at once, audited, without a release.
- A resource cannot be destroyed by a declaration that stopped mentioning it.
- Whatever watches a cluster or an account finds what Lembos made by its marks, without asking the platform.
- A change an autoscaler or a webhook is meant to make is shown, and nobody is told of it as drift.

### Negative

- Delivery is the largest module, and resolution has real fan-out: one desired state reads a spec version, an
  environment version, a blueprint version, instance outputs and the rules. No single domain method can validate it
  end to end.
- A spec version carries a great deal, so fixing one parameter costs a publish of everything.
- A spec names its blueprint version and nothing upgrades it, so upgrading a shared chart is a new spec version for
  every spec that should run it.
- A new slot costs every component a version to pick up — deliberately, and still a cost.
- Slot names are identity. Renaming is add-and-drain, removing takes a drain and then a version without the slot, and
  introducing ids later would re-key every join.
- One slot level per environment; a slot needing a different blueprint belongs in a different environment.
- A slot's state is not in its environment's version history; only the audit log holds it.
- Slot dimensions are open key/value pairs, so nothing checks that `country=DE` means the same thing in two
  slots.

### Rejected alternatives

- **One environment per country** — removes promotion into a stage and a single answer to "what runs in
  production".
- **Topology on the placement rule** — every change in multiplicity becomes a platform edit to a guardrail.
- **Topology or dimension selectors stored on the intent** — they grow or move with the estate.
- **Placing on publish** — placed every environment a version named, including stops no release would reach
  for weeks, and made publishing fail on a slot not yet realised.
- **A slot with an identity of its own**, versioned and pinned — coherent, and unnecessary for any problem
  above.
- **A configuration aggregate versioned beside the spec** — two answers to "what runs here", released and rolled back
  apart, with nothing to check one against the other.
- **A chart pin beside the version a spec is written against**, unpinned meaning "the environment decides" —
  two answers to "what runs here", one checked and one not, and a placement that kept whatever it stood on
  after its spec moved on.

---

← [ADR004: Versioned Building Blocks](./adr004-versioned-building-blocks.md) · [Index](./README.md) · [ADR006: Three-Layer Authorization](./adr006-three-layer-authorization.md) →
