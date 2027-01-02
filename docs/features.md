# What Lembos Does

What Lembos does, feature by feature. Each one names the Module that carries it — the living model is
documented per Module under [docs/domain](./domain/README.md) — and the decision that gave it its
shape, in the [ADR log](./architecture-decisions/README.md).

This document states **intent**. It does not argue the decisions behind it: that is what an ADR is
for, and each feature names the ones that shaped it.

For what Lembos is and who it is for, start at the [README](../README.md).

---

## 1. Software Catalog

Lembos records what software exists and how it is related. The catalog is **purely definitional**: it
holds declarations, never runtime facts, which is what allows one component to run differently in
different places without the catalog having to describe every case.

- **Hierarchy**: business domains nest into a validated ladder; software systems group the components,
  APIs, and resources that form a capability.
- **Typed by contract, not by label**: a component or resource declares the Blueprint that defines it,
  so "what is this thing" resolves to a shape the platform can act on rather than a string.
- **Dependency graph**: what each entity provides, consumes, and depends on, held as references so the
  graph can be traversed without loading the whole catalog. Each entity's page draws it as a map. A dependency
  that a spec version in service reads cannot be removed, so a published version never loses what it reads.
- **Contracts with history**: an API's specification is versioned, because a consumer integrated
  against version 1 needs to see what it agreed to after version 2 lands.
- **Documentation from the team's repository**: a business domain, software system, component, API, resource or
  blueprint names a folder of Markdown in a Git repository, at a branch or tag. Lembos reads it through the source
  access it already has for blueprints, keeps a snapshot pinned to the commit it read, and shows it in the entity's
  Docs tab, with the pages beside the one open. It is read when the source is set, when a person asks, and when a
  pipeline says that a push changed it; a read that fails keeps the documentation read before and says why. The Markdown is rendered and made safe by Lembos, so
  a page cannot run code in a reader's browser or make it call another host; its Mermaid diagrams are drawn and its
  GitHub alerts are shown as alerts. All the documentation a person may read is searched from the Portal's search,
  and a Docs tab searches its own; a match names the page, the heading and every entity that shows it, and opens the
  page there with the words marked.
- **Search across the Portal**: a search at the start of the bar, or Ctrl K (Cmd K on a Mac) from anywhere, looks
  through documentation and the names of business domains, software systems, components, APIs, resources, blueprints,
  environments, execution targets, policies, groups and people, as far as the person may read each. What it finds
  is grouped by kind, and a kind's chip narrows it to that kind. The arrow keys move through it and Enter opens it.

**Modelled by** [Catalog](./domain/catalog/README.md) — BusinessDomain, SoftwareSystem, Component, Api,
ApiSpecVersion, Resource, Documentation · **Reasoning**
[ADR003](./architecture-decisions/adr003-domain-modeling.md),
[ADR021](./architecture-decisions/adr021-documentation-from-team-repositories.md)

## 2. Versioned Building Blocks

Every building block of a software system is a **logical entity plus immutable versions**.
The entity is what everything names; the version is what a deployment pins. The features below depend on this.

- **Reproducibility**: a published version cannot change under anything pinned to it, so replaying a
  deployment a month later produces the same result.
- **Divergence on purpose**: staging one version ahead, a canary slot on a newer artifact, a region on
  an older blueprint — environments differing *is* progressive delivery, not a failure to converge.
- **A review point**: Draft is part of the shared status machine, so every versioned thing has a place to wait
  before it is live.
- **One question, one answer**: "which version is in effect here" means the same thing whether the
  block is a blueprint, an environment, an API contract, a policy, or a workload's spec.

**Modelled by** `Domain/Versioning` — VersionedEntity, PublishableEntity, VersionEntity — and `SeedWork`'s
EntityRef and QualifiedName ·
**Reasoning** [ADR004](./architecture-decisions/adr004-versioned-building-blocks.md)

## 3. Application Configuration Management

Lembos keeps application configuration in the declaration it ships with, consistent across environments without
making every environment difference a developer's problem.

- **Released with the code**: a component's settings are its spec version's values, so the release that names the
  version pins them, its on-release policies review them, and a rollback takes them back — "which
  configuration is running in production" has an exact answer.
- **Layered overrides**: Common → environment → slot, each input merged or overridden by its own rule. A payment
  provider that differs per country is a slot-layer override, not a reason to fork the component or duplicate the
  environment.
- **Shared by the environment**: what every component in an environment reads — a tracing endpoint, a log level —
  is an output the environment declares and each spec reads by name, checked at placement.
- **Secrets by reference**: a value may be a vault path (which may name the environment), a key and an optional
  version. The module is handed a reference it mounts; the secret never passes through the platform.

**Modelled by** [Delivery](./domain/delivery/README.md) — InstanceSpecVersion, InputMergeRule, SecretReference ·
**Reasoning** [ADR014](./architecture-decisions/adr014-input-provenance.md)

## 4. Infrastructure Orchestration

Lembos automates provisioning and turns "how is this built" into a versioned artifact that people can review,
rather than knowledge a few people hold.

- **Blueprints**: a blueprint is an environment's, a component's or a resource's, and each version pins the
  tool it is applied with — Terraform or OpenTofu for a module, Helm for a chart — and its source. An environment blueprint builds a foundation once per
  environment and, optionally, a slot level in each slot on top of it. A version is published only once a connection
  check has fetched it from the fleet that runs it — a version that cannot be retrieved is never handed out and then
  failed on. The tool version a draft pins is chosen from the publisher's own release list — HashiCorp's index for
  Terraform, OpenTofu's tags, Helm's releases — so the pin is always a real release, never a typo that a plan reports
  as a 404. A module moves between Terraform and OpenTofu keeping its state, its providers and its drift
  rules.
- **Outputs a chart says where to read**: a module's outputs are its own; a chart's are read after the install — a value
  it was given, a template over what it was installed as, the secret a value lives in (handed out as a reference, never
  the value), or a field of an object it installed, such as a Service's cluster IP, read once its own tests have passed.
  An output that does not fit its tool is refused when it is written.
- **A version kept in step with its tool**: a draft level's inputs and outputs are imported from the module or chart
  it names. Between imports, each row says how it differs from what the tool declared when it was last read. The tool
  owns a row's type; the author decides who provides the value and what the blueprint answers.
- **Limits a blueprint sets on what a tool takes**: a blueprint can narrow an input's type without changing it — a
  length or a pattern, a range or a step, a number of items, the allowed values. A value beyond a limit is refused. A
  limit that would widen the type, or leave no value that fits, is refused when it is written.
- **Connection checks**: execution targets, blueprint versions and credentials are tried the
  moment they are registered or changed, and on request, so a wrong role, a moved tag or a revoked token is
  reported on the thing that is wrong rather than by the next plan. Each check is listed in its subject's Activity
  with what it found in a few words — "Reachable", "Unauthorized: Git sources" — and opens on its steps and their logs;
  a blueprint's lists its versions' checks and the readings of their sources, and each level of a version says on its
  own whether its artifact can be fetched.
- **Credentials that say what they are for**: a credential — a token, a GitHub App, an SSH key, a cloud account's
  key, role or identity, a kubeconfig — is registered once, under its provider, owned by a group. It says what it may
  be used for and where. A use asks for a credential by purpose and is given only one that allows it, so the holder of
  a secret decides where it goes. Rotating one checks every use of it again, and every time its secret is issued is on
  its audit trail. An installation can declare its own in its configuration: read-only in the Portal, with the secret
  held in memory and never in the database ([ADR018](./architecture-decisions/adr018-connection-checks-and-source-access.md)).
- **Targets that name their credential**: an account or a cluster names the credential it authenticates with — its
  owning group's, or one a group above it provides, such as the platform's AWS role — or registers one with it in the
  same sheet. One account key serves every target in the account; rotating it checks each of them, and a credential a
  target uses cannot be removed from under it.
- **Environments that reach several accounts**: an environment names each account or cluster its modules talk to,
  under the key a module asks for it by — `aws`, `aws.network` — with a region pinned where a provider takes one. A
  slot may name its own targets, and a version is not published while a key a blueprint's tool needs is answered by
  nothing in some slot. Each plan and apply gives its module each provider it needs, each from a short-lived session
  of its own account, and never moves state from where what stands was built.
- **Lembos keeps Terraform and OpenTofu state**: a module's state is kept by the platform unless its author says
  otherwise — every version an apply wrote and the lock a plan or an apply holds, encrypted, and reached by the tool's
  own `http` backend with an access issued to that group's step alone. A module may keep it instead in a target's own
  store — an AWS account's S3 bucket, an Azure subscription's storage, a GCP project's Cloud Storage bucket, or a
  Secret of a cluster. A missing bucket or storage account is made on first use
  ([ADR011](./architecture-decisions/adr011-execution-targets.md)). Each state's versions and its lock holder are shown,
  and an administrator can release a lock a group left behind.
- **Private sources**: a credential opens every repository or registry path under its URL prefixes, across several
  organisations. The most specific prefix wins, so a repository can have a credential of its own; a GitHub App's key
  never leaves the platform, and each fetch is given a one-repository, read-only token.
- **Capability-scoped execution**: work routes only to execution targets that can actually run it, so
  adding a runtime surface means adding a fleet, not changing orchestration logic.
- **Targets that stay with their work**: a target's connection is edited on its page, but it is not pointed at another
  account or cluster while anything stands on it — what was built there would be left behind. How it is reached, such
  as an emulator or a CA, changes at any time.
- **Provenance you can gate on**: artifacts are OCI artifacts identified by content digest and carry where
  they were built from, which is what makes supply-chain guardrails possible. A pipeline registers each build after
  its push with the CI wrappers in `src/Integrations` (GitHub Actions, GitLab CI, Azure Pipelines), signed in as a
  team's own service account.
- **Documentation a tool can quote**: a page is also answered as Markdown, with its entity and the commit it was read
  at, so a script or an AI agent can say where its answer is from.
- **Documentation that follows a merge**: a step in the same CI wrappers tells the platform which repository and ref
  were pushed and which files changed, and the documentation that push touched is read again. The pipeline names no
  entity, and the repository's host needs no webhook into the platform.
- **Compliance**: policy is evaluated before work is dispatched, not audited after it lands.

**What runs today**: Terraform and OpenTofu modules build into an AWS account, an Azure subscription, a GCP project
or a Cloudflare account, each given its providers from the target. Helm charts deploy into a Kubernetes cluster, in a
cloud or on the organisation's own hardware ([ADR011](./architecture-decisions/adr011-execution-targets.md)).

**Modelled by** [Infrastructure](./domain/infrastructure/README.md) — Blueprint, BlueprintVersion,
ExecutionTarget, Credential, Artifact, ArtifactProvenance · **Reasoning**
[ADR004](./architecture-decisions/adr004-versioned-building-blocks.md),
[ADR007](./architecture-decisions/adr007-execution-and-synchronization.md),
[ADR018](./architecture-decisions/adr018-connection-checks-and-source-access.md)

## 5. Environment Management

Lembos manages environments across the whole ladder from development to production, and lets one
environment hold more than one instance of the same workload.

- **Isolation**: each environment is a separate place to deliver into; one may host several systems, or
  be dedicated to one.
- **Multiplicity as a property of the workload**: an environment subdivides into **Slots** — per
  country for data residency, per region for latency — and the workload declares how many it occupies.
  Two systems sharing one production environment can therefore differ.
- **A published version is built at once, in order**: publishing an environment version makes a provision of the
  environment that builds its foundation, then its slots — in parallel unless one depends on another — after the
  versions published before it. A foundation that already stands as asked is not built again. Each level asks
  before-deploy policy of its own plan. A release freeze does not hold the build, and releases into the environment wait
  for it.
- **A draft previewed against the live account**: before a draft environment version is published, a preview plans
  each built level the draft changes, against the real state. The preview changes nothing: nobody approves it and
  nothing applies it. Once the version is published, its apply says whether it planned what the preview did, so a
  reader sees anything that changed in between. A preview planned before the environment was applied, torn down or
  rebuilt is stale: it says since when and why, the publish sheet never shows it as the plan the publish runs, and the
  next ask plans again.
- **Slots are cordoned and drained** at once, with an optional reason, publishing no version and starting no build.
  A cordoned slot takes no new placements and keeps what stands there current. A draining slot has to empty: nothing
  new is released into it, and each placement there is listed as having to leave. A deadline on the drain is a notice
  to the owners, never a removal. The drain is a workflow that waits for the slot to empty and then tears it down,
  unless the person chose to keep the slot.
- **Environments are torn down as one workflow**: every slot drains, each slot is torn down once it is empty, and the
  foundation goes last. Nothing placed is removed for its owners, and a teardown cancelled before anything is destroyed
  leaves the slots schedulable again. A teardown that completes clears its slots' drain, so a torn-down slot reads as
  torn down only.
- **A torn-down environment comes back with one act**: its page says nothing stands, in place of its last build, with
  **Rebuild** beside it, which builds the foundation and every slot the teardown took as one provision. A publish over a
  torn-down environment says that it builds nothing, and offers **Publish and rebuild**, so the version's own build
  brings them back.

**Modelled by** [Delivery](./domain/delivery/README.md) — Environment, EnvironmentVersion, SlotDefinition,
EnvironmentStage, PlacementIntent · **Reasoning**
[ADR005](./architecture-decisions/adr005-delivery-model.md)

## 6. Deployment and Progressive Delivery

Lembos streamlines deployment and treats a rollout as a plan with parameters, not a label.

- **Automated deployments**: intent is resolved, gated, and dispatched as a durable workflow with
  retries and a full history of what ran.
- **Work listed where it acts**: a component's, a resource's and an environment's pages each list their own work —
  releases, rollbacks, applies, previews, drains and teardowns — and open one as its graph, its steps and each step's
  log. A new release is made from the same list. An execution target's, a credential's and a blueprint's pages list
  their checks the same way, each shown only to a reader who may read its subject.
- **Rollout mechanics where they can actually run**: traffic weights, analysis windows, and abort
  thresholds are blueprint parameters rather than control-plane assertions.
- **Sequencing where only the platform can see it**: a slot names the slots it depends on, so a release entering an
  environment deploys a canary or the smallest market first and each other slot once what it depends on is deployed.
  Slots with no order go together, and environments follow one another, each entered once the one before is left. A
  spec version may set its own order for a stage, as rounds of slots deployed together, so one workload goes to two
  regions at once that another takes one at a time.
- **Rollback as a modelled transition**: a rollback is a different type of event from a fresh deployment
  of an older artifact, because policy needs to tell them apart — a rollback frequently has to bypass
  gates a forward deployment must pass. It is asked for from the deployment to return to, and the platform works
  out the build, the spec version and the rollout it reverses.
- **A release is one workflow**: releasing a component's build, or publishing a resource's spec version, lays out the
  whole path at once. Each environment has an entry gate, which asks on-release policy and waits for approvals and
  for the environment to be free; then a deploy per slot; then an exit gate the next environment waits for. Its
  contents are fixed when it is made, so *"in which environments was this build tested before production?"* has an
  exact answer. A newer release replaces an older one waiting at the same environment, a quarantined build goes no
  further, and a person may give a release up until it reaches production.
- **A version's path says what each gate asks**: before any release, an environment's entry gate on the path is
  marked where something gates a release there, and opens a sheet saying what: each on-release policy and who it
  asks to agree, what each build is checked for, and a freeze or a suspension with its reason. A gate that asks
  nothing stays plain.
- **A release waits for what it reads**: an environment is not entered while a component or resource whose outputs the
  version reads is not built there yet, or work made before the release is still changing it, so the deploy never
  reads outputs that are missing or about to change. Where nothing is building it, the reason says what to do and the
  release's owners are told; the dependency's work ending lets the release go on.
- **A release waits at a slot nothing has built**: a release that reaches a slot its environment has not built yet
  waits there, naming the slot, rather than reading as deployed or failing what the earlier stages deployed. The
  provision that builds the slot lets it go on, and a person may give it up meanwhile. A spec version's draft cautions
  about such a slot before it is published, and offers to leave that environment out of the version.
- **Leaving is a release's work too**: a version that stops naming a place ends the placement there through
  its release — a destroy of the release's own, inside that environment after its deploys and before its exit gate
  where the version still runs there, so a move between slots never takes the old one away first — and the draft says
  what it leaves before it is published. A resource goes only as its retention allows.
- **Taking a placement away by hand**: a person tears down a placement with a reason, as a teardown workflow.
  Decommission policy is asked before and again of the destroy plan, a resource's grace period is waited out where
  something stands — a placement that never stood, or whose state is empty, has none — and the state the platform kept goes with what it
  described. Whoever may tear the placement down may **skip the grace**, with a reason the audit log keeps; policy still
  judges the destroy. A spec version that still names the slot places it there again.
  A teardown that stopped before it finished says so on the placement, with its run, and offers **Retry**
  beside Keep.
- **An interrupted apply goes on, and a lost resource is adopted**: an apply cut off partway, by a restarted node
  or a stopped worker, goes on in the same attempt while its new plan does only less of what was approved; any other
  plan asks for approval again. While it waits for the next worker, the run counts down to the next try. A resource that 
  an earlier try at the same instance made, but the state did not record, fails its row with the resource's ID, and a 
  retry may adopt it: the next attempt imports it, so policy and approval see the import. Nothing else is adopted, so a 
  teardown never takes away a resource Lembos did not make.
- **One next step**: a run that ended short, and a placement that is not as its version asks, say what to do next,
  what it does, why, and whether people must approve it. The API serves it, so an agent reads what the Portal shows. For
  a resource left standing it says whether to adopt it, to retry first or replace it, or neither and why.
- **Redeploy, without a new version**: a placement that drifted, was deleted or was torn down runs the version in force
  again. The plan meets policy and approval as any other, and a newer version still comes only along its release path.
- **Capacity-aware execution**: a worker admits tool work only while its container is under its CPU and memory
  targets and its workspace volume has room, up to a ceiling; what it holds back is queue backlog a fleet
  scales on, and the caches a worker keeps are bounded by how recently tool work used them.
- **Every line a tool prints, kept and readable**: a step's transcript is kept whole and encrypted, and a page opened
  during an apply follows it live. It is read only through the platform, under the same permission as the workflow.
  A retention age removes old ones, keeping their first and last lines
  ([Step transcripts](./platform-configuration.md#step-transcripts)).

**Modelled by** [Automation](./domain/automation/README.md) — Workflow, GroupExecution, StepExecution, releases among
the workflows; [Delivery](./domain/delivery/README.md) — Deployment · **Reasoning**
[ADR005](./architecture-decisions/adr005-delivery-model.md),
[ADR007](./architecture-decisions/adr007-execution-and-synchronization.md),
[ADR012](./architecture-decisions/adr012-workflows.md),
[ADR013](./architecture-decisions/adr013-observability.md)

## 7. Drift Detection

**Lembos records what *should* be running and what *is*, as two separate facts.** What runs not being what is
asked for is **out of date**: a deploy would change it. What stands changed outside Lembos is **drift**: found by asking
the tool. Each is shown as a fact, never guessed at, and neither is shown as the other.

- **The question that matters**: recording current state alone answers "what is running" but not "is
  that what we asked for" — which is precisely the question when a configuration was published and
  never deployed, a rollout half-completed, or someone edited a cluster by hand.
- **Out of date as of the last apply**: an apply records the values it applied with and what it built. Whether an
  instance is out of date is known as of the last apply that touched it. An instance with no apply yet is shown as
  unobserved, never as up to date.
- **What is being done, said as it happens**: a placement whose run is under way reads as being created, updated, torn
  down or checked, linked to that run, on every page that lists it. A torn-down placement reads as torn down, never as
  free of drift.
- **Inputs compared with now**: where an input's value now differs from the one applied — a dependency's outputs or
  an environment's values changed since — the instance shows the value now beside it. Inputs that differ make the
  instance out of date, not drifted.
- **What an instance published**: each output its version declares, with the value the deploying run recorded. Only a
  run records an output's value, and a sensitive value is never sent to the Portal. A list or a map reads as its items or
  entries, and a web address as a link.
- **An overview in one answer**: one query says what a component or a resource is, who owns it, everywhere it runs
  with its version, health and whether it is out of date or has drifted, and its latest work, for a script or an AI
  agent that would otherwise join several lists.
- **Where a component answers**: its Overview lists the address each placement published, such as a service's `url`,
  as a link with the environment and slot. The server picks them: any output whose value is an http or https address,
  never a sensitive one.
- **What stands, checked by its tool**: a drift check asks the tool what changed outside Lembos — a refresh-only plan
  for a module, a server-side dry run of each installed object for a chart. A blueprint version can leave out what
  something else is meant to change, such as an autoscaler's replicas; such a change is shown with its rule and not
  counted as drift. So is a module's read-only attribute, which only its provider sets, such as a database's latest
  restorable time. A resource the deployment left that the state no longer records is found too, and offered for
  adoption. A sensitive value is never shown
  ([ADR005](./architecture-decisions/adr005-delivery-model.md)).
- **Checked on a schedule**: a sweep checks every live placement again once its latest check is too old. Drift found
  tells the placement's owners and raises the `instance.drifted` webhook, once for each finding
  ([Drift checks](./platform-configuration.md#drift-checks)).
- **Closed by the next apply**: a release or a rollback that reaches the instance settles what the owners were told
  (`instance.drift-resolved`), as a check that finds nothing does. Nothing acts on drift by itself: a person
  redeploys the version, or a release brings the next.

**Modelled by** [Delivery](./domain/delivery/README.md) — WorkloadInstance, SlotInstance, DesiredState,
ObservedState, InstanceSpec, Environment · **Reasoning**
[ADR005](./architecture-decisions/adr005-delivery-model.md)

## 8. Layered Access Control

**Access control is three layers, not one.** Each answers a different question, and collapsing them
into one mechanism fails whichever mechanism is chosen.

- **Permission** — may this principal do this *class* of thing? Flat RBAC, carried as claims. Cheap,
  and invertible: "who may deploy" is a role query.
- **Ownership** — do they reach *this particular* entity? Group membership, inheriting downward through
  the hierarchy, so a member of a parent group reaches what its children own.
- **Policy** — is this specific intent allowed *right now*? Conditions on facts, evaluated at the
  moment of the request.

RBAC alone cannot express "production is restricted to a few people while anyone may create a dev
environment", which is why all three layers exist rather than one. Which question belongs in which
layer is settled by ADR006.

- **People sign in with their organisation's provider**: GitHub, GitLab, Microsoft Entra ID, Okta, Keycloak, Auth0,
  Google, or any other OpenID Connect provider
  ([Sign-in providers](./platform-configuration.md#sign-in-providers-optional)).
- **The directory can be GitHub, GitLab, Microsoft Entra ID or Okta**: a directory-sourced platform reads an
  organisation or a group over outbound calls only, and a group can confer a role. Membership is also asked at every
  sign-in, so a new member signs in at once and somebody who has left is refused even while the read is failing
  ([ADR010](./architecture-decisions/adr010-directory-sourced-onboarding.md)).
- **Everybody starts with a role**: Viewer by default, or Contributor, Maintainer or none, for somebody invited and
  somebody a directory provisions alike, so nobody's first sign-in lands on an empty Portal.
- **An invitation can be sent again**: somebody who has not accepted yet is sent a new link from their page, for one
  that was lost or has passed its day. Giving them another role before they accept leaves their link good.
- **Password accounts have a second factor**: an authenticator app, with recovery codes. A passkey already counts as
  two factors, and a directory's people use their provider's. **Administrators must have one** outside Development
  ([A second factor for administrators](./platform-configuration.md#a-second-factor-for-administrators)).
- **People see where they are signed in**: one sign-in per browser serves every application in it. The account page
  lists each browser signed in, and a person can sign out one browser or every other one.
- **Machines are principals too**: service accounts hold roles and are measured by the same three layers,
  and the Portal shows each one's roles, effective permissions and reach to Maintainers and
  Administrators. The platform's own machines start out reaching the whole organisation, so a new
  installation can run work at once; an Administrator can narrow one to named group subtrees.
- **Teams own machine accounts**: a service account for a CI system or an integration is created from the
  Portal, owned by a group and reaching what that group owns. It proves itself with a key pair, as every
  machine does: the Portal mints one and downloads the private key once, keeping only the public half, and a
  new key is minted from its page while the old one still works. It holds the roles a person could, archiving
  it revokes what it holds, and the token endpoint budgets each client's requests. The platform's own
  machines are declared in code, authenticate with keys the setup tool mints, and change only where they
  reach.
- **People reach the API from their own tools as themselves**: a script, a GraphQL client or the CLI signs in with
  the device flow as the `lembos-cli` client. The person approves it in a browser, and the tool acts with their roles
  and reach, audited as them (ADR006).
- **The API is described where people work**: the Portal's Platform API page shows the API's address and how to get
  a token, and lists every query, mutation and type of the published contract with its description and the
  permission each root field asks for, grouped by module, searchable and linked. Its playground runs a query as the
  person, in tabs kept in their browser, from a sample for any query or from one of the queries the Portal itself
  runs, with completion and checks against the schema as it is typed; it counts against their API limits like a
  script of theirs, and forgets the tabs when they sign out. A mutation is copied as a cURL command to run with their
  own token (ADR009).
- **A person's AI tool reads the platform for them**: Claude Code, Codex, Cursor, VS Code or another MCP client signs in
  as the person in a browser and gets read tools made from the published API, only those the person may use. It can find
  a component, its overview, its runs and its documentation, and can change nothing. The Platform API page shows the
  settings to copy. A tool hosted elsewhere, such as claude.ai, works once an operator adds its address (ADR006,
  ADR009).
- **Callers outside the platform have budgets**: a script or the CLI signed in as somebody, a pipeline on a
  team's service account, an integration — each may spend so much query cost and make so many changes a
  minute, and is told `RATE_LIMITED` and when to retry once it has. Subscriptions are the platform's own: they
  are in the internal schema only, so no outside caller opens one. An AI agent acting for a person has a smaller budget
  of its own, so it never uses up the person's. The Portal and
  the platform's own machines are not budgeted, and an operator can leave a trusted integration out. An
  address that keeps failing to authenticate is turned away before its tokens reach Identity (ADR009).
- **The Portal acts as the person**, on every read and write, so what a screen shows is what that person
  may see and the audit trail names who clicked. Its one identity of its own is a watcher holding the
  read-only Viewer role, through which every page follows what it shows and re-reads when it changes —
  an announcement is an opaque id, a type and a version, and the reads it provokes are still the person's, save
  a read of their own access that says when to renew their token (ADR013).
- **A person's Portal follows their roles**: a role given or taken away, an archive or a role's permissions changed
  shows on that person's open pages the moment Identity holds it — actions appear or vanish and the page re-reads,
  with no sign-out. Until then the person's and the role's pages say the change is not yet in effect (ADR006). A
  busy Identity delays a renewal and ends nobody's session.
- **Some permissions are machines' alone**: no person holds a permission that yields a usable secret,
  records an execution-plane observation, or mints sign-in accounts — whatever role they are given.

**Modelled by** [Organization](./domain/organization/README.md) — User, Group, Role, Permission,
OwnershipAuthority · **Reasoning**
[ADR006](./architecture-decisions/adr006-three-layer-authorization.md)

## 9. Governance and Audit

Guardrails are versioned, scoped, and recorded, so a compliance question can be answered about the
past rather than only about the present.

- **Policy that can be reconstructed**: an evaluation pins the exact policy *version* it enforced, so a
  later edit cannot silently rewrite what was actually applied.
- **Closed vocabularies where it counts**: a policy scoped to `production` needs the stage it matches
  spelled one way, or the guardrail looks configured and enforces nothing — worse than no guardrail,
  because someone believes they are protected.
- **Rules of four types**: a rule asks that a fact is given (presence), compares it to one value (comparison), asks
  that it is one of a set or none of it (membership), or matches it to a pattern. Each offers only the comparisons and
  values its fact supports.
- **Placement by rule**: which workloads may be placed into which environments, and in how many slots,
  decided by rule rather than by convention.
- **Approvals from the people whose work it is**: a policy asks for a number of distinct people from the group that
  owns the work, or from it and the groups above it, and never names anybody. Only people there holding the approve
  permission agree, for a plan and a release alike, and never the person who asked. Each policy is agreed to on its
  own, on its own row of the policy step, and a rejection for any one of them stops the work. Suspending or archiving
  a policy releases the approvals it asked for: work that then waits for nobody goes on. The sheet that suspends or
  archives it lists that work first, and says which of it goes on.
- **An audit trail by construction**: every domain event is persisted as an audit entry
  unconditionally, whether or not anything reacts to it — but for a workflow's progress through its steps, which the
  workflow records itself, so a trail reads as what was asked, decided and how it ended.
- **Entries that say what happened**: each entry reads as its event's own sentence — "Renamed from payments to
  payments-gateway" — written when the entry is, and names the entity as it was called then.
  The raw facts are one click behind it. A trail is searched by its sentences and narrowed to any of the events it
  holds, each offered with how many entries it has.
- **Who, and through what**: a change that an account made for a person names both, so what an AI agent did for
  somebody is not read as theirs.
- **A bounded trail**: entries older than a retention age are removed, but each entity keeps its newest entries
  ([Audit retention](./platform-configuration.md#audit-retention)).
- **Told what waits on you**: a plan or a release waiting for your approval, and work, a release or a check failing
  in what you answer for, reaches your inbox — the bell beside your account in the Portal, live, and its own page.
  Who is told follows authority: the nearest people in the owning group, or the group above it, who could act. An
  answer elsewhere settles it for everybody it was put to, saying how it ended.
- **Email, Slack and Teams, yours and your team's**: a person chooses per topic what else reaches them, and a group
  can have an address or a channel of its own. Each is connected by a code sent there. A Slack or Teams post updates
  itself once its question is answered, so a channel never keeps asking what was settled. Lembos only calls out to
  these services; nothing calls in
  ([ADR019](./architecture-decisions/adr019-notifications.md); setup in
  [Configuring the platform](./platform-configuration.md#the-mail-relay)).
- **One relay for everything mailed**: invitations, address confirmations and password resets go out through the
  Worker too, from the same address and relay. The relay is an installation credential the Orchestrator checks — it
  connects and signs in — and issues for each message, so no service's settings hold its login. Identity keeps each
  link encrypted until it is sent, then forgets it.

**Modelled by** [Governance](./domain/governance/README.md) — Policy, PolicyVersion, PolicyRule, PolicyFact,
AuditLog; [Organization](./domain/organization/README.md) — Notification, NotificationDestination,
NotificationDelivery · **Reasoning**
[ADR006](./architecture-decisions/adr006-three-layer-authorization.md),
[ADR003](./architecture-decisions/adr003-domain-modeling.md),
[ADR019](./architecture-decisions/adr019-notifications.md)

## 10. Webhooks

A team's own systems — a deployment tracker, an incident tool, a chat bridge, a script — are told what the platform
does as it happens, from a published catalog, rather than polling the API to find out.

- **A group's integration**: a group's webhooks are on its Webhooks tab, added and changed by whoever can change the
  group and seen by whoever reaches it. Each names an HTTPS endpoint, the event types it is sent, and whether what the
  group's subgroups own reaches it.
- **Narrowed where it matters**: a webhook may be limited to particular environments and particular components or
  resources — production alone, say, or one service. Until then it hears everything its group owns. Checks are not
  narrowed.
- **A catalog that is a contract**: eleven types — a workflow group awaiting approval, approved, rejected, started,
  succeeded, failed or cancelled; a check failing and recovering; an instance drifting and its drift resolved — each
  named `dev.lembos.<family>.<event>`, never renamed, with a versioned payload whose JSON Schema is
  committed in `contracts/events` and served at `https://lembos.dev/schemas/events/`. A check recovering is published
  only after it failed.
- **CloudEvents, signed as Standard Webhooks signs**: each request is one CloudEvent with absolute links into the
  Portal, signed with a key the webhook alone has, shown once, which receivers verify with the specification's own
  libraries. Rotating the key keeps the old one signing beside the new for a day, so a receiver changes over without
  refusing anything.
- **Connected by answering**: nothing is sent to an endpoint until it accepts a signed test event, when the webhook is
  added and again whenever its URL changes; a test can be sent at any time, and an endpoint that refused one says why
  where the webhook is open.
- **Sent in order, retried, recorded**: a webhook's events go out one after another, each the same bytes under the same
  id however often it is sent, retried for about a day where the endpoint may recover, and recorded with what the
  endpoint answered. The log keeps thirty days, and **Send again** sends any of it once more.
- **Only to the internet**: outside Development the Worker refuses an endpoint inside a private network, so a webhook
  cannot be aimed at the cluster the platform runs in ([Webhooks](./platform-configuration.md#webhooks)).

**Modelled by** [Automation](./domain/automation/README.md) — Webhook, WebhookDelivery ·
**Reasoning** [ADR020](./architecture-decisions/adr020-webhooks-and-the-event-catalog.md),
[ADR018](./architecture-decisions/adr018-connection-checks-and-source-access.md)
