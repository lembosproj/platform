---
id: adr-018
title: "ADR018: Connection Checks and Source Access"
# prettier-ignore
description: Architecture Decision Record (ADR) for how the platform finds out whether it can reach what it was told about — execution targets, blueprint artifacts, credentials — where that check runs, what it gates, how a credential says what it may be used for, how private artifact sources are authenticated, and how a found source's interface is read and imported.
---

## Context

The platform is told about things it will later have to reach: an account to provision into, a cluster to
install onto, a repository a module or chart lives in, a token that opens it. Each arrives as typed configuration, and
nothing about typing it proves it works. Four forces shape how that is found out.

**A wrong configuration is found by whoever needs it first.** Without a check, the first sign that a role's
trust policy is wrong is a plan failing during `terraform init`, and the first sign a repository moved is a
deployment that cannot fetch its chart — after a release has been approved and somebody is waiting.

**Reachability is a property of a network, not of a record.** The Orchestrator and the fleets that run
Terraform and Helm need not share a network. A check made from the wrong place can pass while every plan fails.

**Credentials must not travel.** Long-lived material stays in the Orchestrator ([ADR011](./adr011-execution-targets.md));
a credential written into a workflow's arguments would be durable in Temporal's history.

**Modules and charts live in private repositories.** A blueprint version pins a coordinate, and its content is frozen at
publish ([ADR004](./adr004-versioned-building-blocks.md)) — so a credential carried on the version could never
be rotated, and one token typically opens every repository of an organisation.

---

## Decision

### One check, many subjects

A **connection check** answers one question about one subject — can the platform reach what this names — and
records the answer on the subject as an observation: writable whatever the subject's state, announced only when
it changes. Three subjects have one today:

| Subject            | Answer recorded                                 | What is tried                                                  |
|--------------------|-------------------------------------------------|----------------------------------------------------------------|
| `ExecutionTarget`  | `VerificationStatus`, `VerifiedAt`, message     | A session from the broker, then the provider's identity call   |
| `BlueprintVersion` | `AvailabilityStatus`, `ResolvedDigest`, message | A fetch of every tool's artifact, exactly as a plan fetches it |
| `Credential`       | `VerificationStatus`, `VerifiedAt`, message     | The credential presented where it is used, first request on    |

A blueprint version also keeps what the fetch of each level's artifact found, beside its one answer
(`OwnArtifactAvailability` and `SlotArtifactAvailability`, each with its message): one check fetches both levels of an
environment blueprint's version, and its one answer is made from both. Publishing reads the one answer; a page shows
each level's own, so a slot level that cannot be fetched never reads as the foundation failing.

Each subject also carries `CheckRequestedAt`, the last ask an answer is still on its way to. It is set when a check is
asked for and cleared by the answer of a check made after it. An ask made while a check runs is about a change that
check may not have seen, so it outlives that check's answer, and the next check is made from it. A check that ends
without answering it, because a step could not ask, closes it with the same rule, in the save that ends the check: so
the field reads "checking" exactly while an answer is coming, and a page needs no rule of its own. It is kept apart from
the answer rather than folded into it as a "checking" value, because asking again does not make the last answer
untrue. Beside it, `CheckRequestedById` keeps who asked, from the change that asked; a local trigger makes the check,
acting as the platform, and makes it as that person, so the check reads as theirs. One the platform asked for itself is
the platform's.

### A check is a workflow

A check is a `CheckConnectionWorkflow` ([ADR012](./adr012-workflows.md)). Its step groups and steps are laid out from
the subject when it is asked for, and each step's report is the answer its recording wrote on the subject. The subject
keeps the latest answer; the check keeps what each of its attempts found. Checks are read as work, in the subject's
Activity: a target's and a credential's list their checks, and a blueprint's the checks of its versions and the
readings of their sources (below). Each row says the check's answer in a few words and opens on its steps and their
logs, for a reader who may read the subject ([ADR012](./adr012-workflows.md)).

| Subject            | Groups, and their steps                                                                                       |
|--------------------|---------------------------------------------------------------------------------------------------------------|
| `ExecutionTarget`  | `target`: probe                                                                                               |
| `Credential`       | `identity`: its issuer; a `source-access/{type}` per type of source it opens; `directory`, where it reads one |
| `BlueprintVersion` | `candidate`, while a proposed source waits: fetch; `version`: fetch, and the slot tool's fetch                |

A check reads nothing: a draft's artifact it finds is read by an inspect of each level it fetched, which its answer
asks for (below).

- **Made where it is asked.** A `…CheckRequested` event maps to a trigger handled in the Orchestrator, one at a time per
  subject. It makes the check with its first attempt and a group execution per group. While a check of the subject
  runs, the ask waits, and the check's end looks again. An ask the latest check was already made for is that check's,
  answered by it or closed when it ends, and never checked twice, which is also what keeps a check that could not run
  from being made again and again: retrying it is a person's call. An ask of a subject with nothing to check — a
  decommissioned target, a version naming no artifact yet — is closed with no check made.
- **What a step's status means.** A check that heard "unreachable" has answered, so its step succeeded; a failed step
  is one that could not ask, after the worker's retries. A step the work did not reach is marked inactive with why —
  the slot tool's fetch when the version's own artifact was not found — and never removed. The attempt ends once its last group has: succeeded, or failed when a step failed.
- **Followed, not polled.** Every step's move is announced on the check and on its subject, so a page showing the
  subject follows the check as it runs, even when the answer does not change.

### A check is asked for whenever the answer could have changed

The subject asks, through a `…CheckRequested` domain event mapped in `WorkflowTriggerMap` (ADR007), on every
change that could change the answer — and on request:

- **Execution target**: registered, generated, connection changed, given another credential, the credential it names
  rotated or checked, generated connection re-synced, or "Check now". A changed connection or credential also clears
  the old answer: a stale Reachable is the reading somebody would rely on.
- **Blueprint version**: drafted with a source, given a candidate source for one of its tools (below), given one
  unchecked, or "Check now". Amending anything but a source — its inputs, its outputs, its tool — keeps the
  answer, because the artifact cannot have moved.
- **Credential**: registered or declared, given what it opens or a change to it, rotated, or "Check now". Its issuer
  is asked first (below); then each type of source it opens is checked, and answers, on its own, and each target that
  names it is asked, and answers, on its own.

There is no scheduled sweep. Plans and applies reach the same things every time and report what fails, so a check is
for the moment of change, not a monitor.

### Real work answers too

A check is made when something changes; plans, applies and fetches happen every day. So every use of a connection
records what it found on the thing it used, through the worker's `ConnectionObserver`:

- **Tool work** records on its execution target: `Reachable` once it has provably reached it — a Terraform plan, which
  reads the provider's API with the issued session; a Helm pass that installed or removed something, since rendering
  is local and an unreadable release is taken for a first install.
- **A fetch** — for tool work or for a blueprint check — records on the credential it was issued, against the type of
  source it opened: accepted when the host asked for it and the fetch went through, refused when the host refused it.

Only what the work proves is recorded. A credential the host never asked for — any public repository — says nothing
about the credential and leaves it alone. A failure is recorded only when its message is unmistakably the
connection's — a refused session or token, an unreachable host, a certificate that does not match — and the phrases
for targets and for credentials are kept apart, because the artifact is fetched inside the step that reaches the
target and a repository refusing a token must not be recorded as the account refusing a session. Tool work that fails
on its own configuration changes no status. Recording is best-effort and never changes the work's own outcome.

### The check runs on the fleet that would do the work

One Temporal workflow, `CheckConnectionWorkflow`, runs one attempt of a check of any subject. It reads the attempt's
steps, then reads the subject on the tool-neutral queue and names the fleet — the module fleet's for an AWS account, an Azure
subscription, a GCP project, a Cloudflare account and a Terraform or OpenTofu module; Helm's for a Kubernetes cluster
and a Helm chart — and the second runs there, so a check is answered from the network tool work would use.
The second activity obtains the credential, tries the subject and records the answer in one step: no credential
is ever an activity's argument or result.

**A check never waits for tool work.** A fleet answers checks on a queue of its own beside its tool's —
`execution-modules-checks` beside `execution-modules`, `execution-helm-checks` beside `execution-helm` — served
by the same process, so the network and identity are still the ones tool work would use. A tool's queue admits each
of its activities as tool work ([ADR012](./adr012-workflows.md)), and a check sent there would wait for whatever held
the slots: at the one slot a developer's machine allows, a credential's "Checking…" would sit behind a cluster's
apply. The check queue
takes a few at once outside that admission. A fleet that serves a tool's queue serves its check queue too; one
without the other leaves that tool's checks waiting on nothing.

**A blueprint version is checked tool by tool, each on its own fleet.** An environment blueprint may apply
Terraform for its foundation and a chart for each slot, and a chart fetched from the Terraform fleet proves nothing
about the fleet that installs it. So routing names a fleet per tool — and one for the tool a proposed source is for —
and the workflow fetches each tool's artifact where it runs, records the version's one answer (runnable only if every
one can be fetched) with each level's own beside it, and on a draft reads each one's interface on that same fleet.
What crosses between those activities is what a fetch found — a status and a digest — never the credential that found
it.

**Nothing a fetch downloads outlives its use.** A check's clone, a reading's checkout and a tool's workspace — the
module or chart, the values, a plan file, a credentialed kubeconfig — are deleted when the activity that made them ends,
whatever its outcome; each pass builds its own, so nothing later reads them. A worker that dies mid-way cannot
clean up, so each new scratch or work directory first sweeps any sibling older than its activity could run.
Toolchains and Terraform's provider cache are kept: they hold no work's data, and are what makes the next plan
fast.

What each check proves:

- **AWS account** — the broker issues a session (so a role that no longer trusts the platform fails at the
  broker, as tool work would), then STS `GetCallerIdentity`, and the account it answers for must be the one the
  target names. An emulator answers with one fixed account for any key, so the comparison is skipped for an
  emulated target.
- **Kubernetes cluster** — the kubeconfig a rollout would write, `/version`, then a
  `SelfSubjectAccessReview` for creating secrets in the target's namespace, which is where Helm records every
  release.
- **Azure subscription** — the broker hands over a service principal's secret, or names the managed identity the
  Worker carries; the Worker signs in for Resource Manager at the subscription's cloud, or its emulator, and reads the
  subscription. A principal with no role on it is refused, naming Reader as the least to give; a disabled subscription
  is misconfigured, since it accepts no new resources. Where the subscription says a location for its state storage,
  the check then reads the state container as a run's backend would, from the blob service: storage not there yet is
  said to be made on first use, and the check makes nothing; a container the principal may not read is refused,
  naming Storage Blob Data Contributor and the storage account to give it on.
- **GCP project** — the broker mints an access token, from a service account's key or by impersonation, or names
  the Worker's own Google identity; the Worker reads the project from Resource Manager in the project's universe, or
  from its emulator. Google answers a project the account may not see as it answers one that does not exist, so a
  refusal says both, naming Browser or Viewer as a role that reads it; a project being deleted is misconfigured, since
  it accepts no new resources. Where the project says a location for its state bucket, the check then asks the bucket
  what the account may do there, as a run does before `init`: a bucket not there yet is said to be made on first use,
  and the check makes nothing; one the account may not keep state in is refused, naming what it lacks and Storage
  Object Admin to give.
- **Cloudflare account** — the broker hands the token over, then the account is read by name. A token that may not
  read it, as one for zones alone may not, reaches the account through the zones of it that it sees; a token that sees
  neither is refused, saying to give it Zone Read or a permission in the account, since no call answers for every
  token.
- **Blueprint version from git** — the remote's reference listing first, which says whether the reference exists
  and which commit it names without downloading anything. Only a version with a path inside the repository — or a
  bare commit, which no listing names — has that one commit fetched, one commit deep and not checked out, into a
  scratch directory deleted after. Tool work fetches the same way, then checks the commit out.
- **Blueprint version from an OCI registry** — the tag resolved to its manifest digest by `HEAD`, through the
  registry's token handshake where it asks for one, so pinning and mismatch detection work as for a commit. Only a
  version with a path inside the artifact has its content pulled. Tool work pulls the one content layer, checks its
  bytes against the digest the manifest names, and unpacks it; a chart packaged as one directory is that
  directory.

  Which layer is the content is read from its media type, because the formats in use disagree: Helm's chart layer,
  OpenTofu's zip module package, or a tarball pushed with ORAS. A manifest with one layer is that layer; an index of
  several manifests is refused, naming the fix.
- **Credential** — see below.

### Publishing a blueprint version requires a check to have found it

A blueprint version is published only from a stored draft whose artifact a check found, with no digest mismatch
(`Blueprint.EnsureVersionPublishable`). There is no publishing a version outright: a version that was never
stored was never checked. Published is the point after which something may pin a version, and a pinned version
nobody can fetch fails at its first deployment.

An execution target is **not** gated. An account is routinely registered before the role trust or network path
it needs exists, and refusing to record it until then would push the record outside the platform.

### A draft's source is checked before it is saved

A coordinate an author writes into a draft is not its source until a check has found it. It is stored as the
draft's **candidate** for one of its tools (`BlueprintVersion.CandidateSource`, with `CandidateLevel` on an
environment blueprint's) and a check is asked for; the source is untouched.

- **The candidate is what the check reads, and what credential issuance reads.** A check of a candidate asks for
  a credential with `Candidate` set, and `issueSourceCredential` opens the coordinate the Orchestrator stores on
  the version — so the rule above holds: no caller points the worker at a location holding a real credential.
- **Recording the answer decides it.** Available, and the candidate unchanged since it was proposed: it becomes
  that tool's source, with its resolved digest, and the rest of the version is checked again if it is not already
  known to be found. Anything else: the source stays, and the candidate keeps the answer, which the Portal shows
  against the field it names. An answer about a coordinate that is no longer the candidate is dropped, so a
  retried activity cannot record twice.
- **A transient answer is not a reason to stop editing.** A coordinate may be saved unchecked
  (`SaveDraftSourceUnchecked`); the Portal offers it only where the host was unreachable or the check erred, never
  where the artifact was not found. Its availability is then unknown, a check is asked for, and publishing still
  waits for one that finds it.

So a draft never names an artifact nobody has found, and an unchecked coordinate is never reported as a problem:
it is pending until a check answers.

### A found source's interface is read by an inspect, and imported like a check

An author does not transcribe a module's variables into input rows: they ask to **import from source** — "Import
inputs and outputs", on a draft level's "Applying it" card, which names the module or chart read — and the level's
rows follow it. Reading is a workflow of its own, an
`InspectModuleWorkflow` for a Terraform level or an `InspectChartWorkflow` for a chart's
([ADR012](./adr012-workflows.md)), about the level's `SourceInterface`, one per version and level. The module behind a
branch moves, so what an earlier reading found is never trusted for an import: the inspect fetches the level's source
as it names it then.

- **Asked as a check is asked.** The `SourceInterface` holds the asks until an inspect is made for them:
  `ReadRequestedAt`, and an import's parts (inputs, outputs), who asked and for which source.
  - A check that finds a draft's artifact asks for a reading of each level it fetched, and of a proposed source once
    it becomes the level's own.
  - `ImportBlueprintDraftInterface` asks for one with the import, and asks for no check.
  - Either ask maps to a trigger handled in the Orchestrator, one inspect at a time per level, and the inspect's end
    closes the asks it was made for, answered or not. An import asked while another waits for the same source joins
    it, so the two sheets can each ask.
- **One group of four steps, fixed when it is made:** `fetch`, `read`, `record` and `import`, the last Inactive from
  the start where no import was asked. The fetch records no availability, which stays the check's.
- **It reads what it fetched**, on the fleet that would run it and with the credential tool work would use: Terraform's
  `variable` and `output` blocks through a narrow HCL parser, which evaluates nothing, or a chart's
  `values.schema.json`, or failing that types inferred from `values.yaml`. A chart reports no outputs of its own. A
  module's **providers** are read with it: each `required_providers` entry with its aliases, and the provider each
  resource type's prefix names where the module declares none. One the module configures in a `provider` block of its
  own is read as its own, so the platform hands it nothing.
- **A type constraint becomes the JSON Schema that means the same**, so the Orchestrator's validator holds a value to
  it. An object is closed, since Terraform silently drops an attribute it does not declare. What JSON Schema cannot say
  — a variable's `validation` messages, an `any` element type — is carried as an annotation the Portal shows beside the
  input, so an author reads a rule before a plan refuses the value. A type inferred from `values.yaml` says nothing
  about extra keys, so whether an object takes any is the author's switch on the version.
- **It arrives in batches**, one row per top-level input or output, through `RecordSourceInterface`
  (`internal:checks:record`), each part naming the inspect's group execution. A chart's values run to hundreds, and
  one document of them would contend with the author's edits on the blueprint's concurrency token for every batch.
  So the reading is its own aggregate, one per version and level (none, on a workload's), and never content: not
  hashed, not frozen, not carried into the next draft. A type deeper than four levels is cut to `type: object`, which
  the forms edit as JSON.
- **The answer on the subject, the progress on the steps.** The `SourceInterface` keeps what was read and how the
  last reading ended. The `read` step reports how many inputs, outputs and providers the module declares, and the
  last batch's recording is held to them. The `record` step counts the batches stored while they arrive. The
  `import` step reports what the import did.
- **An imported row keeps who provides it**, wherever the module's new type still has the place. A row, or a member,
  that the version did not take yet starts as the editor starts one: answered by the environment on an environment
  blueprint, whose inputs are its environment's (ADR014), and by the spec on any other.
- **What a module needs is not imported.** Its providers arrive whole with the reading's first batch, and a finished
  reading of the source the tool names now writes them to the draft as they are — whoever asked for what — since
  they are never an author's to choose ([ADR011](./adr011-execution-targets.md)).
- **The last batch applies the import.** Read, of the source the import was asked for: the parts asked for become
  exactly the module's — rows it newly declares added, rows it no longer declares removed, kept rows taking its
  type, required flag and default. Who provides each is the author's and is kept wherever the new type still has
  the place; a new input or a member the module newly declares starts as the spec's, and a member the author left
  unbound stays unbound. Outputs another side declares — a chart's mappings, an environment's declared ones — are
  left alone. Every change goes through the draft's own commands, so a refusal there is a refusal of the import.
- **An output's type comes from what was applied.** A module's output block declares no type, so where neither the
  module nor the row says one, an output takes the type it was last reported with by an instance of the blueprint's
  published versions: Terraform reports each output's type beside its value at apply, and the deployment keeps it
  ([ADR005](./adr005-delivery-model.md)). The instances are found by the version they were last built from; the latest
  report of each output wins, since a later version may return something else. An author's own type is never replaced.
  A type read before any apply is deferred ([LEP 0001](../../leps/0001-deferred-capability-register/README.md)).
- **Every ending is told.** Unreadable, a source changed meanwhile, a source the inspect could not fetch, a version
  published first, a draft rule that refused: the `import` step reports the reason, which the sheet waiting on it
  shows. Nothing waits for a reading that is not coming.
- **Between imports, each row says how it stands to the tool.** A reading's `comparison` works from the same
  differences an import would apply: each input and output is the same, differs, is not in the tool, or is declared and
  not taken. Only a reading of the source the level names now compares anything. What the tool declares of a row is
  shown as the tool's, since the next import takes it from the tool again (ADR017).

### A credential says what it may be used for

A `Credential` is how the platform proves who it is — a type, the identity that type needs, and a protected secret —
and what it may be used for. Its owner decides both, because they are one decision: where a secret is sent is up to
whoever holds it, and nobody else can point it somewhere new. A use asks for a credential by **purpose**, and is given
only one that allows it.

- **Each purpose is issued by its own operation, under its own permission.** Source access, the directory, a chat
  post, the mail relay and a webhook's signature each have an issuing operation, under the internal permission of
  the use it serves (ADR006): the Execution Agent can be issued a source credential and never the Slack app's token,
  the Notifier the reverse. The credential still answers whether it allows the purpose asked of it, so what limits a
  secret is both who may ask for that use and what its owner said it is for. A new purpose is a new operation and a
  permission for the use that needs it.
- **Source access is the first purpose.** A credential opens one or more types of source, git or OCI, each under its
  own URL prefixes. Each is a row of its own under the credential: what a fetch is matched against across every
  credential, and where a check's answer is written, so recording one never conflicts with somebody editing the
  credential.
- **The directory is the second.** The installation names the one credential its directory is read with
  (`platform:directory:credential`), which marks that credential's directory use as it is reconciled. Like a source
  access row, the use is a row of its own, holding what the last read found: whether it worked, when the roster was
  last read whole and how many people it listed. Every sync and every check records there (ADR010).
- **Execution targets are the third, decided by type.** An AWS, Kubernetes, Cloudflare, Azure or Google credential —
  `AwsAccessKey`, `AwsRole`, `AwsAmbient`, `KubeConfig`, `KubeToken`, `KubeClientCertificate`, `CloudflareApiToken`,
  `AzureServicePrincipal`, `AzureAmbient`, `GcpServiceAccountKey`, `GcpImpersonation`, `GcpAmbient` — opens no source;
  execution targets name it instead, and each records its own answer
  ([ADR011](./adr011-execution-targets.md)). A role, an impersonated account and an ambient identity hold no secret
  at all.
- **A webhook's signing key is decided by type too.** A `SigningKey` allows `Webhook` and nothing else: the one webhook
  that names it is where it applies ([ADR020](./adr020-webhooks-and-the-event-catalog.md)). Nobody registers one. The
  platform generates it when a group adds a webhook, owned by that group and shown once, and it is rotated and removed
  only with its webhook: registering one, rotating it as a credential, moving it to another owner and removing it on
  its own are refused, because a key typed in would be one its webhook's page never showed, a credential's rotation
  would drop the day the old key goes on signing, a key moved would be another group's secret signing this group's
  events, and a webhook left without its key would post with nothing to sign.
- **Each type is an entity of its own, holding its type's identity**: a record with only the fields that type reads,
  saying the rules it decides — whether it holds a secret, what it opens, how a target presents it. The lifecycle —
  owner, secret, rotation, checks, uses — is the abstract credential's, one for every type. On the wire a credential is
  an interface with a type per credential type, carrying its identity's fields, and a request gives a member named for
  its type, with that type's fields and the secret it proves them with (ADR009).
- **Types are grouped by provider** — Git, GitHub, GitLab, Microsoft, Okta, AWS, Google, Kubernetes, Cloudflare,
  Slack, Mail, Webhook —
  derived from the type and never stored, so a list filters and a sheet asks by whose system the credential proves the
  platform to. A `TeamsBot` is Microsoft's, being an Entra app; the Portal draws it with the Teams mark.
- **Rotating checks every use again.** The secret and the identity it goes with are replaced together, and every
  type of source the credential opens forgets its answer and asks for a check in the same commit — and so does every
  target in service that names it. What was accepted was the old secret.
- **Removing it removes its uses.** Sources it opened fall to the next most specific credential, or are fetched
  anonymously. One that a target in service names is not removed: nothing else would authenticate the target.

### The installation can declare credentials

A credential the installation owns — the organisation's GitHub App, a token for its registry — is declared in the
platform's configuration under `platform:integrations:credentials:<name>`, with its type, identity and uses, rather
than registered in the Portal. It becomes the credential `platform/<name>` — or `<namespace>/<name>`, when the entry
names a namespace for the team it serves — of origin `Installation`:

- **Reconciled on every Orchestrator start**, as the built-in roles are: declared when new, brought into line when
  changed — its type included, which the Portal never changes — and removed when its entry goes. Its id is derived
  from its name, so every start finds the same row, with its audit trail and its checks. A change the execution
  targets naming it could not follow — removed, another type, an owner that does not reach them — stops the start,
  naming them.
- **Changed only there.** Every edit from the Portal is refused, naming the key to change instead; an edit here
  would be undone by the next start.
- **Its secret is never written to the database.** It is a secret parameter of its own, `credential-<name>-secret` —
  none for a type that holds no secret: an AWS role, an impersonated Google account, an ambient identity —
  read from configuration into the Orchestrator's memory and given only to the broker. A backup or a restore into
  another environment holds none of them, and rotating one is changing the parameter and restarting — which suits a
  deployment kept in Git, and survives a database reset.
- **Checked on every start.** The secret cannot be compared with anything stored, so presenting it again is the
  only way a rotation in the configuration is noticed — by its uses, and by the targets that name it.
- **Its prefixes are its own.** A prefix a credential registered in the Portal already opens is taken from that
  credential as the Orchestrator starts, and its history says which declared credential took it. The declaration is
  the platform's own configuration, and one that silently opened nothing — because something registered earlier
  held its prefixes — would leave nothing on its page to say why. The Portal then refuses a new clash, so taking
  only ever settles one that existed before the declaration. Two declared credentials opening one prefix are the
  configuration contradicting itself, and stop the start.
- **Its name is not taken.** A credential registered in the Portal with the same name stops the start, naming both:
  a name cannot be taken without renaming a credential under its owner, so either that credential or the
  declaration's namespace changes.

### Private sources are opened by the credentials that say so

A credential that allows source access opens every source whose address starts with any of its **URL prefixes**, at a
path boundary — `https://github.com/acme` covers `acme/infra` and not `acme-labs/infra`. One credential may list
several organisations and single repositories, and one token may open a git host and its registry, each under its
own prefixes. When credentials overlap, the **longest covering prefix wins** across all of them, so a repository can
have a credential of its own inside organisations a shared one covers; the shared one opens everything else. No
prefix belongs to two credentials, so the choice is never a tie, and a credential may not list a prefix another of
its own already covers.

A credential's **type** is fixed for its life, and decides the transport its prefixes are written for:

| Type         | Presented as                                   | Prefixes written                        |
|--------------|------------------------------------------------|-----------------------------------------|
| `HttpsToken` | A username and a token, over HTTPS             | `https://…`, or `host/path` for OCI     |
| `GitHubApp`  | A one-repository, read-only installation token | `https://…`                             |
| `SshKey`     | A private key, over SSH                        | `git@host:path` or `ssh://…` — one form |

Three more types read a directory and open no source: a **`GitLabToken`** and an **`OktaToken`**, each a token its
instance's API takes by itself, and an **`EntraApp`**, an Entra application's tenant, client id and client secret. A
GitHub App reads a directory too.

### Every credential is asked of its issuer

A use's check answers a question about a place — this token against these repositories, this role in this account —
and can fail for reasons that are not the credential's. So every credential has a check of its own besides: whether the
system that issued it still accepts it, and as whom. It is asked when the credential is registered, declared, rotated
or checked, whatever it is used for and whether anything uses it yet, so a revoked token reads as revoked on its own
page before anything trips over it. A row of its own, as a use is, holding the answer, who the issuer said it was,
and when the issuer says it stops accepting it, where it says: a Cloudflare token's verification gives its expiry.

Each identity says where it was issued, which is where its own check goes:

| Type                                    | Says                                                                    | Asked                                                                                                                   |
|-----------------------------------------|-------------------------------------------------------------------------|-------------------------------------------------------------------------------------------------------------------------|
| `HttpsToken`                            | the host that issued it (`url`)                                         | GitHub's or GitLab's `/user`, or a registry's handshake                                                                 |
| `SshKey`                                | the `host` it authenticates to                                          | an SSH session, against the host key it pins                                                                            |
| `GitHubApp`                             | its API                                                                 | `/app`, signed as the app — by the Orchestrator                                                                         |
| `EntraApp`                              | its tenant, in Entra's public cloud                                     | a client-credentials token — by the Orchestrator                                                                        |
| `GitLabToken`                           | its instance (`url`), gitlab.com unless said                            | `/api/v4/user`                                                                                                          |
| `OktaToken`                             | its organisation (`url`)                                                | `/api/v1/users/me`                                                                                                      |
| `AwsAccessKey`, `AwsRole`, `AwsAmbient` | an emulator's `emulatorUrl`, else its partition's STS                   | STS `GetCallerIdentity` — a role assumed first, here                                                                    |
| `KubeConfig`                            | its server, inside it                                                   | the server's version, then a self-subject review                                                                        |
| `KubeToken`, `KubeClientCertificate`    | the `serverUrl` that issued it, its CA                                  | the same                                                                                                                |
| `CloudflareApiToken`                    | the account that owns it, else its user                                 | `/accounts/{id}/tokens/verify`, or `/user/tokens/verify`; then its name and its owner's, where it may read them         |
| `AzureServicePrincipal`                 | its tenant, in Entra, or an emulator's `emulatorUrl`                    | a client-credentials token for Azure Resource Manager — by the Orchestrator                                             |
| `AzureAmbient`                          | the Worker's managed identity endpoint                                  | a token for Azure Resource Manager from the managed identity it names, on the Worker                                    |
| `GcpServiceAccountKey`                  | Google's token endpoint in its universe, or an emulator's `emulatorUrl` | its key exchanged for an access token — by the Orchestrator, so the key never leaves it                                 |
| `GcpImpersonation`                      | IAM Credentials in its universe, or an emulator's `emulatorUrl`         | `generateAccessToken` for the account, as the Orchestrator's own Google identity — by the Orchestrator                  |
| `GcpAmbient`                            | the Worker's metadata server                                            | a token from the Worker's own Google identity, then tokeninfo for which account — on the Worker                         |
| `SlackApp`                              | Slack's API; the workspace is the token's                               | `auth.test` — by the Orchestrator                                                                                       |
| `TeamsBot`                              | its tenant, in Entra's public cloud                                     | a Connector token, and a Graph token whose roles hold `User.Read.All` and `Channel.ReadBasic.All` — by the Orchestrator |
| `SmtpRelay`                             | the relay (`url`), how it is reached, a login                           | a connection and a sign-in, nothing sent — by the Orchestrator                                                          |
| `SigningKey`                            | the platform, which generated it                                        | never checked — the webhook it signs for says whether it works                                                          |

Each is the one question every principal may ask, so a refusal is the credential's, never a policy narrowing what it
may do. A signing key has no issuer to ask but the platform, so it is never put to a check and asking for one is
refused: whether it works is its webhook's endpoint accepting the signed test event (ADR020). The host an HTTPS token
names does not limit what it opens: a GitHub token opens github.com and ghcr.io both.

The Orchestrator asks the issuer itself where it holds the key — a GitHub App's, an Entra app's, the Teams bot's, an
Azure service principal's, a Google service account's, an impersonated Google account's — so only the answer leaves. It also asks Slack, which it
already speaks to, and the mail relay, whose login it holds. An AWS role is assumed there too, so a trust policy that
no longer lets the platform in is the answer. Everything else is issued to the Worker for that one check, from the
fleet that would use it, and audited on the credential. A Kubernetes server without its own CA is verified against
the public roots, which the broker says explicitly — never by skipping verification.

Where an issuer has one public endpoint that nearly everyone uses — GitHub's API, gitlab.com, Entra's public cloud,
AWS's STS — an identity that names none is issued there, and says so as its issuer, so the common case is never the one
that has to be spelled out. An emulator, a self-managed instance or GitHub Enterprise Server says its own. Entra's
national clouds serve Graph — and Teams its Connector — from hosts of their own as well, so they wait for both to be
said. The rest of this section is about uses.

**A GitHub App's private key never leaves the Orchestrator**, by the arrangement ADR011 makes for cloud sessions:
each issue signs a JWT as the app, finds the app's installation for the address's owner — so one credential covers
every organisation the app is installed in, and a new one the moment it is installed there — and mints a token
narrowed to that repository and to reading its contents, good for an hour. An owner the app is not installed for is
refused with that reason, which a check records as `Unauthorized`. A repository-scoped request GitHub fails on (a
5xx, or a 422) falls back to an installation-wide token — wider in which repositories, never in what it may do. The
GitHub client does not retry: minting is not idempotent, and retries would hold an issue past the Worker's own timeout,
which retries the whole issue.

**SSH is carried by SSH.NET, registered with LibGit2Sharp as the `ssh` transport** libgit2 is built without. libgit2
still speaks git — negotiation, packs, objects — over an exec channel running `git-upload-pack`, so a key works
from the worker's distroless image, which has neither `git` nor `ssh`. The key for one fetch is set beside the call
in an `AsyncLocal`, because libgit2 creates the transport itself and the registration is global to the process.

**libgit2 reads no git configuration but the repository's own.** The worker points its global, XDG and system
search paths at an empty directory, so a developer's `url.….insteadOf` cannot turn a fetch into a different one on
a laptop than in the image.

The secret leaves the Orchestrator these ways, each behind the internal permission of the use it serves — held only by
the machine that does that work — and each audited on the credential (`credential-issued`, naming what it was for).
What leaves is **a record per transport** — a token, presented over HTTPS or to an API; an SSH key; a Teams bot's
Connector token with its app and tenant; a mail relay and its login; a signing key — so a reader matches the one it
can use rather than guessing the transport from which fields are set:

- **For a fetch**, `issueSourceCredential` (`internal:execution:source-credentials`), named by a blueprint version
  and, on an environment blueprint's, its level — never a URL or a credential — so a caller can only obtain a
  credential for a source some blueprint names, and the audit row says which source it was for. Tool work and checks use
  the same path. The broker asks again whether the credential opens that type of source before it reads the secret.
- **For a documentation read**, `issueDocumentationCredential` (`internal:execution:source-credentials`), named by an
  entity's documentation and the read running — never a URL — so a caller obtains a credential only for a repository
  some entity's documentation records, and only while that read runs. It is source access like a blueprint's: the same
  credentials, prefixes and audit row ([ADR021](./adr021-documentation-from-team-repositories.md)).
- **For a check of the credential**, `issueCredentialForCheck` (`internal:checks:material`), for each type of source
  it opens, with the address chosen by the Orchestrator: the newest source a blueprint fetches with it, or its first prefix when none does.
  Each is issued with what to present there, or refused with the reason — already the check's answer; the directory's
  presents nothing, since it is read as a sync reads it. A credential's own check is answered by the Orchestrator, or
  presents an access or the session a step would be handed.
- **For reading the directory**, `issueDirectoryCredential` (`internal:directory:credential`) — the credential is the
  one the
  installation names, never the caller's choice — narrowed to reading members: a GitHub App's installation token for
  one organisation with `members: read` and nothing else, a Graph token the Orchestrator obtains for an Entra app by
  its client credentials, or a GitLab or Okta token as it is. The Worker reading the roster holds no directory secret, and
  every read is audited on the credential.
- **For notifications and mail**, `issueChatCredential` (`internal:notifications:chat-credential`) with the channel —
  the Slack app's bot token, or for Teams a Connector token minted per use, with the bot's app id and tenant, which the
  Orchestrator obtains from Entra with the bot's client secret as it obtains the directory's Graph token, so the secret
  never leaves — or `issueMailRelay` (`internal:notifications:mail-relay`) — the relay's address, how it is reached
  and its login, for a message the Notifier is about to send (ADR019). Each is the one credential the installation marks so, asked inside the activity that posts or sends.
- **For a webhook**, `issueWebhookSigningKey` (`internal:webhooks:signing-key`) with a `webhookId` — the webhook names
  its key, so a
  caller obtains only the key a webhook the platform records signs with — for a request the Notifier is about to sign
  (ADR020). It issues the key and, for a day after a rotation, the key before it (`retiringKey`), which signs beside
  it.
- **For a session on an execution target**, `issueExecutionTargetSession` (`internal:execution:target-sessions`), named
  by the target — the credential is the one it names, or its parent's, never the caller's choice — as ADR011 describes.
  The request names the workflow step it is for. For a check's step it is answered only while that check's attempt runs;
  for an instance step group's step, only while the group is going and only for a target its first step resolved. The
  row is written on the target and on the credential both.

What either finds is recorded against the credential, the purpose and the type of source the issued access names; a
directory read by `recordDirectoryRead`, which finds the directory's credential itself, so a sync that could not even
be issued a token records that too.

**A credential is checked without anything to fetch.** A token on GitHub — github.com, or Enterprise Server at
`/api/v3` — or on GitLab at `/api/v4` is put to the host's own API: whether it is accepted at all, and whether it can
see what each prefix names, a repository, an organisation or a group. That answers for an organisation as readily as
for a repository, so a credential is checked the moment it says what it opens rather than once a blueprint happens
to fetch from under it. GitHub's API says only that an organisation exists, not which of its repositories a token
may read, so each repository is still checked when a blueprint fetches from it. An SSH key is accepted or refused by the session alone; a GitHub App by minting its token,
which proves the key and the installation.

Where a host has no API this knows, the credential is presented the way a fetch would, but **up front**: the
smart-HTTP reference advertisement with the token in the first request, the registry token handshake for OCI, the
repository's reference listing over an SSH session. A fetch only sends credentials when challenged and a public
repository never challenges, so fetching would pass a wrong token; presented up front, a wrong token is refused.
There, a prefix naming an organisation stays unchecked until a blueprint names a repository under it.

### Recording a check is its own permission

Recording what a check found takes `internal:checks:record` — and how a read of the directory went,
`internal:directory:reads` — never a subject's `:write`. The agent that checks a subject must not thereby be able to
register a target, re-point one, or publish the version it just checked. Pinned by `MachineRoleReachTests`.

---

## Consequences

### Positive

- A misconfiguration is reported where it was made, minutes after, on the subject's own page — not by a failed plan.
- A revoked or expired credential reads as such on its own page before anything trips over it, whatever uses it.
- A published blueprint version is known to have been fetchable at publish, by the fleet that runs it.
- An author imports a module's or chart's inputs and outputs rather than typing them, and each row then shows where it
  differs from the module.
- One credential per organisation opens every module and chart in it, rotates in one place — checking each type of source it
  opens again — and is audited per use.
- Where a secret is presented is decided by whoever holds it: a team cannot point the platform's token at a host of
  its own.
- A leaked machine key obtains only the secrets that machine's own work needs, because each purpose is issued by its own
  operation.
- No SSH host is trusted on first use: every SSH credential pins the host key it accepts.
- A check stops at the digest, and tool work checks the bytes it unpacks against it, so a moved tag is found and the
  bytes applied are the ones the manifest names.
- An installation's own credentials live in its configuration, can be kept in Git, and survive a database reset.
- Every subject is checked the same way, so a fourth is a route, a probe and an arm in the trigger map.

### Negative

- **A path check downloads the whole artifact.** One commit carries every file of the repository at that commit, and
  an OCI layer is one archive, so a check of a path inside a large repository or package is slow. A content layer over
  256 MB is refused.
- **A check's cost is not counted as tool work's.** Tool work's admission does not see the check queue, so the CPU,
  memory and scratch space checks take are bounded only by how many a fleet takes at once.
- **A module's interface is only as good as the platform's parsers.** HCL is read narrowly and anything beyond
  literals and type constraints is skipped. A chart without a schema has its types inferred from example values, so an
  empty list or a null reads as untyped until the author says otherwise.
- **The registry protocol and the SSH transport are the platform's own code.** Each format's media types and the
  host-key check are maintained here, not in a tool everybody uses.
- **An SSH credential needs its host's fingerprint first.** The author has to go and read it before the credential can
  be registered.
- **Checks of one blueprint's versions collide.** Each records on the one `Blueprint` aggregate, so several checked at
  once conflict on its concurrency token; Temporal's retry settles it, at the cost of a failed attempt per collision.
- **A new use of a credential is a new operation.** It adds an issuing operation and an internal permission for the
  machine that needs it.
- **A declared credential is rotated by a restart.** Its secret lives in the configuration, so changing it takes a
  new start of the Orchestrator, and its check answers only once that start presents it.
- **A GitHub App credential depends on GitHub's API answering** at every fetch, not only at the check — an outage
  there stops fetches a stored token would not.

### Rejected alternatives

- **Testing a connection before saving it** — the material would have to reach a worker unsaved, through a
  workflow's history, or the Orchestrator would test from a network tool work does not use.
- **Importing rows chosen from a diff** — an author picking what to take from a stored reading would import from a
  module that may have moved since, and the diff of a chart's hundreds of values is a page nobody reads. A fresh
  reading that the rows follow, with who provides each kept, is what an author asking to import means.
- **`terraform-config-inspect`** — HashiCorp's reader has no published binaries; carrying a Go build into the
  toolchain for what a parser of literals does is the larger cost.
- **A credential on the blueprint version** — frozen at publish, so it could never be rotated, and repeated on
  every version of every blueprint in an organisation.
- **Rules beside the credential, managed apart from it** — a team could point a credential its parent holds at
  sources of its own choosing, a host of its own among them, and a blueprint there would be handed the parent's
  secret.
- **A permission per purpose** — a narrower reach for each machine's key, but every new purpose would have been a
  permission and a role change.
- **Gating execution targets on a successful check** — accounts are legitimately registered before they work.
- **Exempting checks from the count of tool work, on the tool's queue** — Temporal reserves a slot before it polls and
  names the activity only once a task has arrived. At the ceiling no poll opens, so a check there still waits; and a
  poll kept open for one would bring back tool work as readily, which the worker must then take over its ceiling.
- **A scheduled sweep** — plans and applies already exercise every connection that matters, and report it.

---

← [ADR017: Portal Page Conventions](./adr017-portal-page-conventions.md) · [Index](./README.md) · [ADR019: Notifications](./adr019-notifications.md) →
