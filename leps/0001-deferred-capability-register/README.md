---
title: Deferred Capability Register
status: deferred
authors:
  - '@craftsman-lembos'
owners:
  - '@craftsman-lembos'
project-areas:
  - craftsmen
creation-date: 2026-08-08
---

# LEP: Deferred Capability Register

- [Summary](#summary)
- [Motivation](#motivation)
  - [Goals](#goals)
  - [Non-Goals](#non-goals)
- [Proposal](#proposal)
- [Design Details](#design-details)
  - [Governance and audit](#governance-and-audit)
  - [Authorization](#authorization)
  - [Durable execution](#durable-execution)
  - [Organization and identity](#organization-and-identity)
  - [Delivery](#delivery)
  - [Infrastructure](#infrastructure)
  - [Catalog](#catalog)
  - [API surface](#api-surface)
  - [User interface](#user-interface)
  - [Distribution](#distribution)
- [Release Plan](#release-plan)
- [Dependencies](#dependencies)
- [Alternatives](#alternatives)

## Summary

The capabilities that were **considered, understood, and deliberately not built**, each with why and with
the observation that would make it worth building. This is not a backlog and nothing here is scheduled; it
exists so a deliberate deferral is distinguishable from an oversight.

Planned work and defects live in issues.

## Motivation

A decision not to build something leaves no artifact. Six months on, a deferred capability is
indistinguishable from one nobody noticed, so it is either rediscovered from scratch or re-argued from the
beginning. The reasoning is the expensive part and the part that gets lost.

### Goals

- Record every deliberately deferred capability with **why** and a **trigger**.
- Keep the ADRs free of speculative work, so they describe what *is*.

### Non-Goals

- Scheduling, design, or bug tracking. A trigger occurring is a signal to move the entry into an
  implementable LEP, not an obligation.

## Proposal

One document grouped by area. Each entry has **Deferred**, **Why** and **Trigger**. An entry leaves when it
is built (into an ADR) or ruled out (into an ADR's rejected alternatives).

## Design Details

### Governance and audit

**Refusals in the audit trail.**

- *Deferred:* recording refused commands — permission failures, policy denials — in `AuditLog`.
- *Why:* the telemetry behavior ([ADR008](../../docs/architecture-decisions/adr008-orchestrator-application-layer.md))
  records every refusal as a classified span. `AuditLog` is transactional with a business change, and
  letting an unauthorized caller append rows to the compliance record is a denial-of-service surface.
- *Trigger:* a compliance question telemetry retention cannot answer. The likely shape is an allowlist of
  auditable refusals, which makes *which* refusals are auditable a governance decision.

**Audit entries kept past their retention.**

- *Deferred:* archiving an entry before retention removes it — to object storage, through the store run transcripts
  already use ([ADR013](../../docs/architecture-decisions/adr013-observability.md)), or exported to an outside system.
- *Why:* `platform:audit:retention` keeps a year by default, and an entity's newest few entries whatever their age
  ([ADR003](../../docs/architecture-decisions/adr003-domain-modeling.md)). A copy kept elsewhere would need its own
  access rules and a way to read it back, for a need no installation has stated.
- *Trigger:* an organisation bound to keep its audit trail longer than it wants the database to hold it.

**Policy evaluation history.**

- *Deferred:* a queryable record of every policy evaluation, independent of the work it gated.
- *Why:* an `EvaluatePolicy` step's report pins the exact policy versions that judged the work, so "what was
  enforced here" can be answered.
  "How often does this policy fire" is an authoring question, not an audit one.
- *Trigger:* someone needing to know what a policy affects before tightening it.

**Policy facts declared ahead of a supplier.** A fact with nothing to supply it would hold all the work its rule
covers as Indeterminate, so each of these joins `PolicyFact` only with its supplier.

- *`target.provider`, `target.region`:* suppliable now. A slot's target is bound when the slot is realised, its
  provider is its type and its region its connection, so `InstancePolicyCheck` can gather both. *Trigger:* a residency
  or provider rule someone wants to write.
- *`time.day-of-week`, `time.hour-utc`:* a change window is judged on the clock where something runs on a
  schedule; a request-time reading would decide the same intent differently on a retry. *Trigger:* the delayed
  promotion-time conditions ([ADR015](../../docs/architecture-decisions/adr015-releases.md)), which bring the
  phase a window is judged at.
- *`configuration.has-plaintext-secret`:* needs a subject on publishing a spec version that inspects its values.
  *Trigger:* a rule that must refuse a literal where a secret reference was expected.
- *`component.type`, `resource.type`:* never. A component's or a resource's type *is* its blueprint, which a policy
  names through its scope.

**Policies delegated to an external evaluator.**

- *Deferred:* a policy version handing its decision to an evaluator outside the platform, named by
  `PolicyVersion.ExternalEvaluatorRef`.
- *Why:* nothing consults one. A version naming an evaluator always decides `Undecided`, "which was not
  consulted", so offering the field in an editor would promise a guardrail that does not exist. The field stays
  in the model so a stored version still reads; no editor writes it
  ([ADR017](../../docs/architecture-decisions/adr017-portal-page-conventions.md)).
- *Trigger:* a rule `PolicyFact` cannot express and an organisation actually needs. It waits on an external
  call reporting back through Temporal, as a promotion-time condition that calls out does (ADR015).

### Authorization

**Conditional approval rules.**

- *Deferred:* rules about when people may agree — "not in production on a Friday" — and answering "which plans may
  Alice approve" cheaply for list screens.
- *Why:* who approves is already policy's
  ([ADR006](../../docs/architecture-decisions/adr006-three-layer-authorization.md)): a policy's conditions choose the
  work, and its approval requirement says how many people agree and from which groups, each policy on its own. What
  remains needs approval-phase policy subjects (above) and facts about time.
- *Trigger:* a conditional approval rule an organisation actually needs.

**Scoped `RoleAssignment`** — a role granted within a group subtree only.
- *Why:* flat RBAC × ownership reach covers the cases seen so far.
- *Trigger:* a team needing an administrator for its own subtree and nowhere else.

**Reach-limited reads** — a team seeing only what its subtree owns.
- *Why:* reads are platform-wide by decision ([ADR006](../../docs/architecture-decisions/adr006-three-layer-authorization.md)):
  a developer portal exists to be browsed, environments are reached by admission rather than ownership, and a
  read that hid them would hide where a service runs. Visibility of a *class* of thing is the permission
  layer's question already.
- *Trigger:* an installation hosting organisations that must not see each other, which is tenancy rather than
  reach — group subtrees as tenants, with every list, cross-reference and deep link in the Portal rendering an
  unreachable entity as absent rather than as a refusal.

### Durable execution

**Per-request idempotency keys.** Commands invoked by activities are idempotent by comparing against the
state asked for, which suffices while one workflow writes a given aggregate. *Trigger:* two writers of one
aggregate, or an operation whose target state is not derivable from the command.

**A test that cancels mid-apply, for each tool.** The execution plane's cancel path — interrupt, wait the grace period,
kill ([ADR012](../../docs/architecture-decisions/adr012-workflows.md)) — is tested against real processes and captured
output. Mid-apply it was proved by hand before 1.0.0, against a real AKS cluster and Azure subscription. Helm was
interrupted and rolled back with `--atomic`; a Worker killed during that rollback left it pending, and the retry
finished it. Terraform was interrupted rather than killed, and the retry took the state lock and planned no changes.
No test repeats either, so a change to the cancel path or a tool's runner is checked by unit tests alone. *Trigger:*
a change to the cancel path, or relying on cancel for a production apply.

**Superseding a pending trigger.** A trigger made irrelevant by a later change still runs; workflows converge
on current state, and the one irreversible effect (an invitation email) re-reads before sending.
*Trigger:* a workflow whose external effect cannot be made conditional on current state.

**A durable engine without a server.** Temporal is the heaviest dependency the chart installs, and the one a small
organisation is least likely to run already. A library that checkpoints workflows to the Postgres the services already
have — DBOS Transact is the design that fits — would remove it from the chart. It is not taken because no .NET
implementation is usable yet, and because the platform would have to build the engine properties ADR012 depends on
most. The engine is confined to the Worker and `Lembos.ServiceDefaults.Temporal`, so a swap moves nothing else. A
replacement must have six properties: durable steps recovered after a crash, per-step heartbeats and timeouts,
cancellation that reaches the running step, routing of work to a fleet by tool, schedules with overlap control, and
workflow identity the Orchestrator can address. *Trigger:* an official .NET SDK reaching a stable release with those
six properties, or a prospect declining the platform over Temporal for whom Temporal Cloud is not an answer.

### Organization and identity

- **An inbound Teams endpoint.** Lembos only sends to Teams (ADR019): the bot has no messaging endpoint, so Lembos
  learns nothing Teams tells a bot. An endpoint would allow setup without pasting ids, show an app removed from a team
  before a post is refused, connect by messaging the bot, and let people approve from a card. *Why:* it would be the
  first call the platform takes from a chat service — a public HTTPS endpoint, every request a token to validate — and
  nothing yet needs more than the Portal gives. *Trigger:* people who want to approve without leaving Teams, or an installation where the app is removed
  often enough that a refused post is too late to learn it.
- **Teams in national clouds.** The bot is reached in Microsoft's commercial cloud only: its token from
  `login.microsoftonline.com`, posts through `smba.trafficmanager.net`, people found in `graph.microsoft.com`. GCC, GCC
  High and DoD each have token, Connector and Graph hosts of their own, so a `TeamsBot` would say its cloud and the
  Orchestrator and the Worker would take every host from it — as Entra's national clouds wait to be said for the
  directory ([ADR018](../../docs/architecture-decisions/adr018-connection-checks-and-source-access.md)). *Trigger:* an
  installation whose tenant is in one of them.
- **Per-principal origin for user management.** The mode is deployment-wide, so a directory plus a few
  contractors outside it cannot coexist. *Trigger:* that organisation.

### Delivery

- **Proposing how each input is answered.** An imported input starts as the spec's, and its author chooses a provider
  and an answer for every row: `image.tag` from `artifact.tag`, an environment's name from `environment.name`, a
  contract output from `environment.outputs.*`. Rules written by name — a fixed table of what an input called
  `region` or `image` usually reads — were designed and dropped: they hardcode a decision that belongs to
  the module and its author, and cover only the names someone thought of. Deferred as an agent's: it proposes a
  provider and an answer per row from the module's own interface, the vocabulary the version may read
  (`valueVocabulary`, with the contract's names) and what other blueprints answer, each with its reason; the author
  accepts or edits it on the input's sheet, and the server holds a proposal to the same checks as any row, so it can
  only name what the vocabulary holds. *Trigger:* an agent able to act on the platform's commands, or authors
  annotating imported modules at a scale where choosing every row by hand is the cost.
- **An automatic redeploy after drift, a quarantine, or a target's lost capability.** Drift is found by the drift
  sweep, which tells the owners and raises a webhook ([ADR005](../../docs/architecture-decisions/adr005-delivery-model.md)).
  `ArtifactQuarantinedDomainEvent` and `ExecutionTargetCapabilitiesChangedDomainEvent` are raised and recorded. Nothing
  changes infrastructure because of them: drift is closed by the next deployment a person or a release asks for, what
  runs a quarantined artifact is replaced by hand, and a bound instance's eligibility is checked again at its next
  placement. The design is a trigger per event in `WorkflowTriggerMap`
  ([ADR007](../../docs/architecture-decisions/adr007-execution-and-synchronization.md)) that starts a workflow — a
  redeploy for drift and for a quarantine, a re-admission for a lost capability — run by the Drift Reconciler and
  gated by the existing `DriftReconciliation` policy category, so an organisation says which environments converge on
  their own. *Why:* it would be the one change the platform makes with no person or release behind it. *Trigger:* an
  organisation asking for environments that heal themselves.
- **Ephemeral environments.** An environment with a lease and an expiry, such as one per pull request. A spec
  version's placement is concrete, so an environment created after the spec was published is in nobody's path and is
  reached by no release. The design: an ephemeral environment is a **clone of a named template** and takes its place
  while it lives, so every intent naming the template places into the clone; a release **targeted at the clone
  alone** carries the pull request's build; expiry is an implicit environment version dropping every slot, so its release tears the placements down and then the slots, with no third
  mechanism; and a resource's retention is not read there — the lease is the declaration that everything in it is
  disposable. *Trigger:* a team asking for pull-request environments, once placements and slots can be taken down
  by intent.
- **System releases.** Several components released together, moving through their paths as one. Joining several
  components' paths is most of the complexity, and nothing needs it yet. The design: a release workflow whose
  subject is the software system, an item per component with its build and spec version, an entry and an exit gate per
  environment shared by the components whose path enters it (one approval for all of them), a deploy group per
  component and slot, and the queue read by any component two releases share.
  *Trigger:* a team whose components must reach production together.
- **Release templates.** `SoftwareSystem` plus the stage ladder already derive a release's contents and path.
  *Trigger:* a contents rule not derivable from the system.
- **Configuration as an artifact.** A component's configuration built and versioned apart from its image — a
  bundle published to a registry — and named by a release beside the image, so it changes without a new spec
  version and still travels through a release and its policies. A release item would carry several artifacts by
  role (`image`, `config`), the vocabulary would read each as `artifact.<role>.*` with `artifact.*` still the main
  one, and a blueprint would name the roles it reads, so a release missing one is refused when it is created. The
  platform passes where the bundle is, never what is in it
  ([ADR014](../../docs/architecture-decisions/adr014-input-provenance.md)); until then, configuration ships inside
  the image or the chart, or as the spec's values. *Trigger:* a team whose configuration is built apart from its
  image and must change without a spec version.
- **Rotating several secrets together.** A secret answer names a vault path, a key and optionally a version; nothing
  groups several so that they move as one. *Trigger:* a rotation that must be all-or-nothing across inputs.
- **Release-graph templates.** A named, shareable shape a release graph starts from — never a pin.
  *Trigger:* authoring duplication in practice.
- **Environment transitions and target exhaustion.** Upgrading a cluster by publishing a version that points
  a slot at a new target and draining the old one; capacity as an observed signal. Every part exists except
  the orchestration. *Trigger:* the first in-place cluster upgrade.
- **A third parameter provider** (a per-team profile). Two providers may prove too few. *Trigger:* a value
  that is neither the spec's nor the environment's.
- **What changed between two releases.** The server comparing a release with the one before it of the same
  subject, or any named, and returning the differences as data — the artifact (tag, digest, the commit it was
  built from) and the spec version (tag, values, chart pin, intent, path) — drawn as a line in the release header,
  a version bump called out, with the whole comparison in a dialog. A group's plan already says what a deployment
  will touch, and the release names its artifact and spec version. *Trigger:* a reviewer who has to open two spec
  versions side by side to see what a release changes.
- **Rollback as a new release.** Releasing an earlier release's artifact and spec version again, as a new release
  named for what it reverses, ready at once and walking its path like any other — so a stage the reversed release
  reached is reached again, and nothing is undone behind the history's back. Offered on a release that has ended
  and reached a stage. One deployment can already be rolled back, and a new release of an earlier build does the rest by
  hand. *Trigger:* a rollback that has to go back through every stage the bad release reached.
- **Partial releases.** The New release sheet listing the path's stages, every one ticked; an unticked stage drawn
  skipped and counted as passed for what follows, so a release still cannot reach production without passing a
  stage, only without passing every one — for a hotfix, and later for an ephemeral environment targeted on its
  own. It changes how a release walks its path, and whether a policy may forbid leaving a stage out is still open
  ([ADR015](../../docs/architecture-decisions/adr015-releases.md)). *Trigger:* a hotfix held for a day in stages
  that cannot affect it.
- **A spec kept as a file beside the code.** A component's spec version written as a YAML or JSON document in its
  repository and saved as a draft from there, so nobody retypes it. Specs are written a section at a time
  ([ADR017](../../docs/architecture-decisions/adr017-portal-page-conventions.md)), so a document would apply through
  the section commands, all of them in one unit of work, never through a whole-version amend, so a file cannot pass
  rules a section enforces. It saves a draft and never publishes.
  *Trigger:* a CLI, or a team asking to keep specs under review with their code.

- **Conditions that take time or call out.** A release window, a bake time before the next stage or between a
  release's destinations, an approval that times out, and a hook into an external workflow are the conditions a path might
  want beside approvals. Each would be a promotion-time policy's —
  scoped to the environment, never written on the path — and each waits on the clock or on somebody else, so each
  needs a delayed trigger in Temporal reporting back as an event
  ([ADR015](../../docs/architecture-decisions/adr015-releases.md)) before it can exist. *Trigger:* a destination
  that must hold a promotion until a window opens, a stage has baked, or an outside system agrees.
- **A promotion approval that also counts as a plan review.** A promotion is agreed before any plan exists and a
  review after it (ADR015), so a destination whose policies ask both asks twice. A promotion-time approval could replace
  the review where the plan matches what was promoted; for now the two stay separate. *Trigger:* production
  approvers asking twice for one change, where the second answer has never differed from the first.
- **A preview of a workload's draft spec version.** An environment's draft is previewed against what is built
  (`previewDraftVersion`, [ADR012](../../docs/architecture-decisions/adr012-workflows.md)): a plan of each built level
  it changes, which changes nothing. A component's or a resource's draft spec version has no such preview: what it
  would change is read only once a release plans it at a destination. It would be the same workflow type with the
  workload as its subject: a preview step group per placement the draft changes, judged by the spec version's own
  build of each. *Trigger:* authors asking what a spec version would change before they publish it, or a CLI that
  plans a draft spec.
- **`spec.version` answered for all work.** It is the one name in a blueprint's vocabulary some work lacks, so it is
  offered as not always resolvable ([ADR014](../../docs/architecture-decisions/adr014-input-provenance.md)). It is
  missing where work reaches a placement that no spec version placed. No path makes such a placement any more;
  closing it is confirming that none is left and offering the name as always resolvable. *Trigger:* a blueprint that needs `spec.version` everywhere.

- **How a dependency binds across slots.** A dependency reference names a catalogue entry, and which instance it
  binds to across slots is not declared: an interim rule reads the dependency in the consumer's slot, else in its one
  slot, else nowhere ([ADR014](../../docs/architecture-decisions/adr014-input-provenance.md)), so a component in
  `eu-west` reading a database realised only in `eu-north` reads that one, silently. The design is a binding mode per
  reference, derived at publish from the two spec
  versions' intents, recorded on the version and overridable by the author:

  | Dependency occupies | Consumer occupies | Binding                                                         |
  |---------------------|-------------------|-----------------------------------------------------------------|
  | one slot            | several slots     | `EnvironmentScoped` — the single instance in the environment    |
  | the same slots      | the same slots    | `SameSlot` — one candidate per slot; refused loudly when absent |
  | several slots       | one slot          | refused — the author names one (`PinnedSlot`)                   |
  | a subset            | a superset        | refused — a consumer slot has nothing to bind to                |

  A later change to either side's intent produces a diff rather than a silently different binding, and the slot
  drain plan gains a row for bindings pinned to the draining slot. *Trigger:* a consumer and a dependency placed in
  different slots of one environment.
- **A drain that moves what needs no decision.** `slotDrainPlan` reports what must leave a draining slot; the rows
  needing no decision — a component also running elsewhere — could be acted on automatically. *Trigger:* drains
  frequent enough that moving those rows by hand is the cost.
- **Generated targets draining with their slot.** A target an environment blueprint's level generated keeps accepting work while
  its slot drains ([ADR011](../../docs/architecture-decisions/adr011-execution-targets.md)). *Trigger:* the first
  drained slot whose generated target is still chosen for new work.
- **A slot with no target of the needed type refused at placement.** A placement into a slot offering no target of
  the type a blueprint needs is accepted, and the work there fails at its first step. *Trigger:* a placement accepted
  and then refused when work reaches it, often enough to confuse its author.
- **A workload instance recording its target.** Only a deployment records where its tool ran. *Trigger:* a view of
  workloads that must link to where each one runs.

### Infrastructure

- **A level's contract as code.** A level's inputs and outputs kept beside the module or chart they describe and read
  at import, so the providers, answers and output sources the tool's own files cannot hold come with each tag. Editing
  them as documents in the Portal would be a second editor of what the table already edits, with two readers and
  writers per tool. A chart could carry Lembos's part in its own `values.schema.json` under `x-lembos`, which Helm
  leaves alone; a module could in a `"//"` property, which Terraform ignores in any block. *Trigger:* teams asking to keep a blueprint's contract in the module's or
  chart's repository, or to write one with their own tools.
- **Trying a level's contract before it is published.** On a draft, what each of the blueprint's answers comes to in an
  environment and slot the author picks, with the names only a placement knows (`resource.*`, `component.*`,
  `spec.version`, the build) said as known when placed; and a value typed in an input's sheet, checked against its
  type and limits. A spec version's page already shows what its inputs come to in each place it runs, and the spec
  and environment forms check a value against the narrowed type as it is typed.
  *Trigger:* authors publishing a version only to find out what an answer comes to.
- **Inputs typed from an example.** A chart with no `values.schema.json` gives the import nothing typed. Its
  `values.yaml`, or a module's example `tfvars`, could give each input a type from its value, offered at the import
  for the author to keep or change. *Trigger:* charts without a schema imported often enough that typing their inputs
  by hand becomes the work.
- **A spec's values written as a document.** A spec version's values written in the editor as a `values.yaml` or a
  `tfvars` is, completed and checked in the browser against one object schema made of the blueprint's checked input
  types, and checked by the server once, on save, by the command that saves them now. *Trigger:* specs with so many
  values that a form, one value at a time, is slower than writing them.
- **A string's format as a limit.** An input's sheet narrows a string by its length, a pattern and the values it may
  take; JSON Schema's `format` (`email`, `date-time`, `uri`, `hostname`, `ipv4`) would be one more limit, checked by
  the server like the others and refused in a spec's form before publish. *Trigger:* authors writing patterns for
  what a format says in one word.
- **A credential held in a vault.** A credential whose secret the platform reads from the organisation's vault at
  each session — a path and a key, as a secret answer names — rather than holding it encrypted. It would be a
  credential whose secret has another source, never a field on the target (ADR011). *Trigger:* an installation that may not let a secret leave its vault, and a vault client the
  Orchestrator can call.
- **Federated cloud credentials.** A credential with no secret anywhere: the cloud trusts a token Lembos signs. The
  Identity Server, already an OIDC issuer, would sign short-lived tokens per session, with a signing key of their own
  and the credential as the subject (`credential:<id>`), so a cloud trusts exactly one Lembos credential. Entra, AWS
  and GCP each trust such a token through their own federation. The issuer must be reachable from the cloud over
  public HTTPS. `azurerm` reads such a token once, so an apply that outlasts it (about an hour) may not refresh. *Trigger:* an installation that may hold no cloud secret and whose Workers do not run in that cloud.
- **Entra's national clouds.** An `EntraApp` is issued tokens by the public cloud and reads the directory from its
  Graph (ADR018). A national cloud signs in and serves Graph at hosts of its own, and the US Government's two levels
  share a sign-in host while their Graph hosts differ, so an app there needs both said rather than one derived from
  the other. *Trigger:* the first installation whose tenant is in one.
- **On-premises sites.** A cluster on the organisation's own hardware is a `KubernetesCluster` (ADR011). A site
  target type would be only for what a cluster target cannot do: machines with no Kubernetes API, reached over SSH or
  through a hypervisor's API such as vSphere or Proxmox, or a network the Workers cannot reach, where an agent inside it
  would take the work. *Trigger:* work that must run on the
  organisation's own machines where the Workers can reach no Kubernetes API.
- **What an artifact holds.** Every artifact is an OCI artifact, so it has no type of its own: a chart is a
  blueprint's tool, and a Lambda or Functions zip, a static site or a jar is pushed to a registry with ORAS, keeping
  its digest, tag, registry credentials and fetch check. The artifact would record the media type its registry
  reports for it (the manifest's `artifactType`, else its config's media type), read when it is published rather than
  declared by the pipeline, and offered to a module as `artifact.mediaType`; a Terraform component blueprint would
  read the file by digest. An archive source of its own (S3 or HTTP) only if a team cannot push to a registry.
  *Trigger:* the first component deployed from an artifact that is not an image.
- **Artifacts kept by count.** A component's artifacts are never removed: every build a pipeline registers stays,
  quarantined or not. A count per component would keep the newest builds and every one a release, run or placement
  references, and archive the rest rather than delete them, leaving the bytes to the registry's own lifecycle
  policy. *Trigger:* a component whose artifact list runs to thousands.
- **More state backends.** `PgState` (a key and an optional schema; a row in `{schema}.states`, advisory locks) waits
  until Postgres is reachable as an execution target or a credential, a `PostgresServer` target type. `consul`, `cos`,
  `oss` and `remote` wait for a target type that reaches them. *Trigger:* an installation whose state must live
  somewhere the current backends do not reach.
- **OpenTofu's state encryption.** OpenTofu can encrypt a level's state and plan before they leave the Worker, set
  through `TF_ENCRYPTION`, so that reading them needs a key as well as read access to where they are kept. The platform
  already encrypts the state it keeps, and a bucket it makes for S3 state is encrypted at rest; that protects the
  disks, not the state from somebody who may read the bucket or, for Kubernetes state, the Secret. The shape: offered
  on the OpenTofu tool only where state lives in a target, and refused with the platform's state, whose stale-write
  check reads the state's serial and lineage. A move to Terraform is refused while what stands is encrypted, since
  Terraform cannot read it. Still open: where the key comes from — an AWS KMS key in the account that keeps S3 state, a passphrase held as a platform
  secret, or both — and whether S3's own customer-managed KMS keys are the simpler answer for S3 state, since
  Terraform reads that state too. *Trigger:* an installation whose state in a target must not be readable by
  everybody who may read where it is kept.
- **A drift detector in the cluster.** A controller watching the objects labelled `lembos.dev/instance` (ADR005), which
  tells the Orchestrator as soon as one changes or goes rather than at the next drift sweep, and names the instance
  by the label alone. The marks are already on every object a release installs, so it needs nothing of the charts.
  *Trigger:* drift that matters within minutes rather than hours.
- **Marks on every Azure resource.** What `azapi` makes carries `lembos-instance` and `lembos-instance-type` through
  its `default_tags` (ADR005), but only where the resource sets no tags of its own: `azapi` merges nothing into one
  that does. `azurerm` has no tags for every resource, so what it makes carries a mark only where its module tags it.
  One way in: the Worker hands the marks to a module that declares an input for them. *Trigger:* drift or ownership
  that must be read from an `azurerm` resource itself.
- **An output's value recorded by hand.** Only a run records what an instance published (ADR005), so a consumer reads
  what stands. An output its tool cannot report is read another way on its version today: a template, a reference, a
  value the environment declares. A value set by hand would be marked as such, kept until the next run replaces it,
  and set only by those who may deploy there. *Trigger:* an output no tool can report and no version can read.
- **An output's type read before any apply.** A module's output takes the type an earlier version's instance reported
  at apply (ADR018), so a module never applied offers none. A plain `var.x` passed through could take its variable's
  type, and a resource attribute its type from `terraform providers schema -json`, after an `init` the inspection does
  not run today. *Trigger:* outputs a first version must type before anything is applied.

### Catalog

- **API specifications linked from private sources.** A spec version that links its document rather than holding it
  is read anonymously, by the Portal's server (`SpecDocumentFetcher`), each time it is shown: a document in a private
  repository or behind an internal host answers 401 or 404, and the version page says the document could not be
  shown. Deferred: reading it with the credential whose prefix covers its URL, where one does — the same
  longest-prefix match a blueprint source uses
  ([ADR018](../../docs/architecture-decisions/adr018-connection-checks-and-source-access.md)), presented in the
  credential type's HTTP form. The read then moves from the Portal into the Orchestrator: a
  GitHub App's key never leaves it (ADR018), and a page must not hold credential material — so it becomes a field on
  the spec version the server answers. Once the platform can read a linked document, its readiness can parse it as an
  inline one is ([ADR017](../../docs/architecture-decisions/adr017-portal-page-conventions.md)). One wrinkle to
  settle then: a raw file is served from another host than its repository (`raw.githubusercontent.com` against
  `github.com`), so a credential's prefix and a document's URL do not match as written. *Trigger:* a team whose
  contracts live in a private repository and are linked rather than pasted.
- **Documentation published with an artifact.** The CI step (the GitHub Action, the GitLab component, the Azure
  Pipelines task) could attach a component's documentation folder to the artifact version it publishes, so the Docs
  tab shows, for each placement, the documentation of the build it runs rather than the branch's latest, which is what
  is read now ([ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md)). Deferred (2026-12-17): it covers only
  components, needs every team's pipeline to change, and the branch read covers every entity as it stands.
  *Trigger:* a spec or definition kept as source code in its repository, where its documentation is linked beside it;
  or a team whose runbooks must match the version deployed, not the branch.

### API surface

- **`If-Match` enforcement.** A stale write already fails the database's concurrency check with
  `PRECONDITION_FAILED`. Earlier refusal needs an attribute, a header filter, a scoped accessor, a
  repository hook seeding `OriginalValues`, and `ETag` emission — a partial build is worse than none.
  *Trigger:* a caller that must know it lost a race before starting side effects.

### User interface

- **Addresses that name what they open.** A page whose subject has a unique name is addressed by it —
  `/workspace/components/checkout/cart-service`, the namespace and the name as two segments — rather than by its id:
  the catalog entries, blueprints, environments, execution targets, credentials, placement rules and policies (users,
  service accounts, artifacts and instances stay by id). The design: a page resolves the name to its
  id with a `…ByName` query and then loads by id as now, and an id address is replaced by the named one once loaded,
  so `/go`, notifications and bookmarks keep working; a name that finds nothing is looked up among the renames the
  audit trail records, every renamable aggregate raising one with its old and new name, and the page moves to the
  current name saying it was renamed. Open: groups and roles (unique names with spaces) by their encoded name or by
  id, and which links the Portal draws become named — about 130 are built from ids. `…ByName` is missing for
  credentials, placement rules, groups and roles. *Trigger:* people sharing addresses they cannot read, or the CLI
  addressing things by name.
- **The placement preview in the place dialog.** What a placement would admit, and which slots it would take —
  held slots shown as held, not as available — drawn as its choices are made. *Trigger:* authors placing by trial,
  reading the refusal to learn what a rule allows.
- **The Portal in WebAssembly, or Auto.** It renders on the server (`InteractiveServer`), so every person holds a
  circuit: memory and re-render work on the Portal pod, sticky sessions behind a load balancer, and a SignalR round
  trip on each change of the `Immediate` fields the Portal uses throughout. WebAssembly would move that work to the
  browser, and its subscriptions would carry the person's own token. Against it: a larger first load, the GraphQL
  client and tokens in the browser, and every page's code shipped to it. *Trigger:* the Portal pod's memory or
  sticky sessions limiting how many people an installation serves.
- **Localisation.** Shared components take strings, so retrofitting is mechanical. *Trigger:* a second
  language.
- **Phone layouts for every page.** Some pages set a phone layout (ADR017); most are checked at tablet width only.
  *Trigger:* an on-call flow that approves or aborts away from a desk.
- **References and templates edited as code.** Both are typed into plain fields — a template as free text, a
  reference through a list that completes whole names but says nothing until the row is saved. A code editor would
  complete a reference segment by segment (`environment.` then `slot.` then `name`), each name with what it reads and
  whether it always resolves, the contract's outputs and dimensions included; offer the same completion inside a
  template's `{{ }}`; complete a chart's output vocabulary (`values.*` against the input types, `release.*`);
  and mark a name the vocabulary does not hold where it is typed. `Shared/DocumentEditor` already runs CodeMirror
  with a grammar per document, and the `valueVocabulary` query (with `versionId`, the contract's names) is what to
  complete from — so this is an expression mode of that editor fitted to a table cell, not a new editor.
  *Trigger:* authors finding a wrong name only when the row is refused, often enough to slow annotating a module.

### Distribution

**Integration packages.** A tool, a target type or a credential type added as a package, the way Aspire adds an
integration. Each package would have three parts, each registered by one call in its service:

- an Orchestrator part: its domain types, how they are stored, its GraphQL types and its members of the write inputs;
- a Worker part: its tool's plan, preparer and executor, or its target's session and checks;
- a Portal part: its type descriptor, its fields components and its GraphQL documents.

The platform would reference the packages when it is built, and never load them at runtime. Loading at runtime would
undo three build steps the platform depends on: the exported schema, which is the contract
([ADR009](../../docs/architecture-decisions/adr009-api-surface-and-service-defaults.md)); the client generated from
it; and the one migration history. The main change is to the closed sets: the tool, target and credential types would
become keys checked against a registry as each service starts, which changes
[ADR003](../../docs/architecture-decisions/adr003-domain-modeling.md) and
[ADR004](../../docs/architecture-decisions/adr004-versioned-building-blocks.md). The storage of each type's fields,
the GraphQL `@oneOf` inputs and the Portal's type descriptors would each be built from the registry. The tools and
clouds the platform already carries — Terraform, OpenTofu, Helm, AWS, Azure, GCP, Cloudflare, Kubernetes — would move
behind the seams first, which tests them before the contracts become a published SDK. *Trigger:* a tool, target or
credential type the platform will not carry itself, or an installation that wants to ship its own.

## Release Plan

Not applicable: this LEP ships no code. It is reviewed whenever a module changes shape, since that is when a
trigger is most likely to have occurred unnoticed.

## Dependencies

None.

## Alternatives

- **Issues instead of a document** — an issue tracker is for scheduled work; unscheduled deferrals there make
  the backlog dishonest.
- **`TODO` comments** — cannot hold the reasoning, and several entries have no code to attach to.
- **ADR consequences sections** — carry the sharpest of these already, but most entries span several
  decisions or none.
