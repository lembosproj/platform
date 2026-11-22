# Infrastructure — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md),
versioning in [ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md), and artifact
provenance in [ADR005](../../architecture-decisions/adr005-delivery-model.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Infrastructure holds the *means* of delivery: the blueprints that provision things, the surfaces those
things run on, and the built artifacts that get deployed.

Everything here refers outward to something the platform does not own, and the model's job is to name
it precisely enough that a deployment is reproducible and a placement rule can select against it.

Three aggregates, answering three questions:

- **Blueprint** — *how* is a building block provisioned or deployed?
- **ExecutionTarget** — *where* can work run?
- **Artifact** — *what exactly* is being deployed, and where did it come from?

---

## Terms

The words these pages, the ADRs and the Portal use for blueprints, one line each:

- **Blueprint** — what something is built from, named, of one type: an **environment blueprint** (`EnvironmentBlueprint`), what an
  environment stands on; a **component blueprint** (`ComponentBlueprint`); or a **resource blueprint**
  (`ResourceBlueprint`).
- **Workload** — what lands in an environment: a component or a resource, whose blueprints are `WorkloadBlueprint`s.
- **Tool type** — which tool a version is applied with (`BlueprintToolType`): Terraform or OpenTofu for a module, Helm
  for a chart. A blueprint declares the one its new versions' tools are made with (`Blueprint.ToolType`). Publishing a
  version applied with the other module tool moves the declaration to it; a chart and a module change only by
  `ChangeToolType`.
- **Foundation** — the level built once per environment and shared by every slot: the landing zone.
- **Slot level** — the level built once per slot on top of the foundation, by the version's slot tool (`SlotTool`);
  a version may have none.
- **Runs on** — the environment blueprints a workload's version is designed against (`RunsOn`), which say what it may
  read of an environment and where it may land.

---

## Ubiquitous language

| Term                             | Meaning                                                                                                                                                                                                                                                                                                                          |
|----------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Blueprint**                    | What an environment, a component or a resource is built from: of one type, accumulating immutable versions. Decouples what to provision from how.                                                                                                                                                                                |
| **BlueprintVersion**             | One version of a blueprint, of its blueprint's type (`EnvironmentBlueprintVersion`, `ComponentBlueprintVersion`, `ResourceBlueprintVersion`): its tool, input and output rows, and what only its type holds. Content immutable once published.                                                                                   |
| **EnvironmentLevel**             | One of the two levels an environment blueprint's version builds, and each of its rows is at: `Foundation`, once per environment, or `Slot`, once per slot on top of it. A workload's version has none.                                                                                                                           |
| **InputDefinition**              | One input the tool building a level takes — a workload's one tool, an environment blueprint's foundation or slot tool: its type, whether it is required, who may supply it, and what the blueprint answers itself.                                                                                                               |
| **OutputDefinition**             | One output the tool building a level returns: its type, and its `OutputSource` — the tool's own, read by the platform after the apply, or each environment's answer — which also says whether it is sensitive.                                                                                                                   |
| **InputProvider**                | Which side supplies an input by hand: `Spec` (the developer) or `Environment` (the platform, on an environment blueprint only). A *provider*, not an owner — a blueprint naming `spec` for `sizeClass` says only that the developer is the side permitted to answer.                                                             |
| **EnvironmentContract**          | What a blueprint version may read as `environment.outputs.*` and `environment.slot.dimensions.*`: what every environment blueprint it runs on publishes and requires of every slot, or, for an environment blueprint's slot level, its own. Nothing where it names none.                                                         |
| **DimensionDefinition**          | A slot dimension an environment blueprint version requires of every slot — `region` — and so promises to what runs on it.                                                                                                                                                                                                        |
| **OutputFallback**               | What an environment blueprint version answers for an output name it stopped publishing — a literal, or another output it publishes at either level — so older readers keep resolving.                                                                                                                                            |
| **ValueExpression**              | How one value is said, a record per case: a literal, a reference, a template, a derivation or a secret. An author's value on a spec or environment version, and the blueprint's own answer on an input.                                                                                                                          |
| **DeclaredValue**                | What an input comes to before any side supplies it: a `ValueExpression`, or an object assembled member by member.                                                                                                                                                                                                                |
| **ValueReference**               | A read from a closed vocabulary, a record per scope: a dependency's output, `artifact.*`, the context, `environment.outputs.*`, a level's `outputs.*`, or a step's `values.*`.                                                                                                                                                   |
| **BlueprintArtifactSource**      | Where a level's module or chart lives, a record per type: `GitSource`, a repository's URL at a ref, or `OciSource`, a registry, a package in it and a tag. Each may name a path inside the artifact and pin a digest.                                                                                                            |
| **BlueprintTool**                | How a version, or one level of an environment blueprint's, is built and applied: its artifact source, the tool's pinned build, and for a module its state and providers. One record per `BlueprintToolType`: Terraform, OpenTofu or Helm.                                                                                        |
| **BlueprintVersionAvailability** | An observation about whether a version's artifact was fetchable when last checked: the version's one answer, made from every level's fetch, with each level's own beside it. A draft is published only once it is `Available`.                                                                                                   |
| **Connection check**             | Trying, from the fleet that would do the work, whether the platform can reach what an execution target, a blueprint version or a credential names — recorded on it as an observation. A workflow, listed as work in its subject's Activity.                                                                                      |
| **SourceInterface**              | What a draft's module declares — one level's, on an environment blueprint's — read by an inspect, and the import an author asked for from it. Importing makes the rows the module's and keeps who provides each.                                                                                                                 |
| **Credential**                   | How the platform proves who it is — a git or registry token, an SSH key, a GitHub App, a directory token, a cloud or cluster credential, a chat app, a mail relay, a webhook's signing key — and what it may be used for. Grouped by provider. Owned by a group; a use asks for one by purpose, a target or a webhook names one. |
| **CredentialSourceAccess**       | One type of source a credential opens, under its URL prefixes, with the check that found it accepted there. The most specific prefix across all credentials wins.                                                                                                                                                                |
| **CredentialDirectoryUse**       | That the installation reads its directory with this credential, and what the last read found — when the roster was last read whole and how many people it listed.                                                                                                                                                                |
| **CredentialIdentityCheck**      | Whether the system that issued a credential still accepts it, and as whom — asked of the issuer itself, whatever the credential is used for.                                                                                                                                                                                     |
| **ExecutionTarget**              | A connection the platform authenticates to and runs work against — an AWS account, an Azure subscription, a GCP project, a Cloudflare account or a Kubernetes cluster — through a credential it names, owned by its group or one above. Registered by an explicit act; a cluster may instead be generated by a level.            |
| **Artifact**                     | A specific built thing, an OCI artifact in a registry, identified by content digest, with the provenance of its build — no type: a chart is a blueprint's tool, and anything else an OCI artifact of its own media type.                                                                                                         |
| **ArtifactProvenance**           | Where an artifact came from — repository, commit, build reference — and what has been attested about it.                                                                                                                                                                                                                         |

---

← [Catalog — Behaviors](../catalog/behaviors.md) · [Domain index](../README.md) · [Infrastructure — Structural Model](./structural-model.md) →
