# Infrastructure — Structural Model

```mermaid
graph TD
    Blueprint["Blueprint"]
    BlueprintVersion["BlueprintVersion"]
    Tool["BlueprintTool"]
    Source["BlueprintArtifactSource"]
    ExecutionTarget["ExecutionTarget"]
    Artifact["Artifact"]
    Provenance["ArtifactProvenance"]
    Credential["Credential"]
    SourceAccess["CredentialSourceAccess"]

    Component["Component<br/>(Catalog)"]
    InstanceSpecVersion["InstanceSpecVersion<br/>(Delivery)"]
    EnvironmentVersion["EnvironmentVersion<br/>(Delivery)"]
    SlotDefinition["SlotDefinition<br/>(Delivery)"]
    EnvironmentInstance["EnvironmentInstance<br/>(Delivery)"]
    WorkloadInstance["WorkloadInstance<br/>(Delivery)"]

    Blueprint -->|"owns"| BlueprintVersion
    BlueprintVersion -->|"applied with"| Tool
    Tool -->|"built from"| Source
    Credential -->|"opens, per type of source"| SourceAccess
    ExecutionTarget -.->|"names, owned at or above it"| Credential
    SourceAccess -.->|"by URL prefix"| Source

    Artifact -->|"has"| Provenance
    Component -.->|"built into"| Artifact

    InstanceSpecVersion -.->|"written against"| BlueprintVersion
    EnvironmentVersion -.->|"pins its environment blueprint"| BlueprintVersion
    EnvironmentVersion -->|"names, by key"| ExecutionTarget
    SlotDefinition -.->|"may override target"| ExecutionTarget
    WorkloadInstance -.->|"pins"| BlueprintVersion
    WorkloadInstance -.->|"pins"| Artifact
    EnvironmentInstance -.->|"bound to"| ExecutionTarget
```

## Blueprint is typed by what it provisions

`BlueprintType` is Resource, Component, or Environment, and it is fixed for the blueprint's life. A
blueprint that provisioned a Resource yesterday and an Environment today is two different blueprints, and
every catalog entry referencing it would silently mean something else.

The type is the axis every consumer matches on, so a `PlacementRule` resolving a workload is never
offered a blueprint meant for an environment, and an `EnvironmentVersion` is never offered one meant for
a component.

Each type is a class of its own, and so is each type's version
([ADR003](../../architecture-decisions/adr003-domain-modeling.md)). What every version holds is the abstract
`BlueprintVersion`'s — its `Tool`, its input and output rows, a candidate source and its availability — and each type
adds only what it has:

| Blueprint              | Version                       | What only it holds                                                                     |
|------------------------|-------------------------------|----------------------------------------------------------------------------------------|
| `EnvironmentBlueprint` | `EnvironmentBlueprintVersion` | levels, a slot tool (`SlotTool`), generated targets, slot dimensions, output fallbacks |
| `ComponentBlueprint`   | `ComponentBlueprintVersion`   | the environment blueprints it runs on (`RunsOn`, on `WorkloadBlueprintVersion`)        |
| `ResourceBlueprint`    | `ResourceBlueprintVersion`    | the same: a workload's, like a component's                                             |

`ComponentBlueprint` and `ResourceBlueprint` share an abstract `WorkloadBlueprint`, and their versions an abstract
`WorkloadBlueprintVersion`: "workload" as the delivery model uses it, what lands in an environment. A command for one
type refuses another in the words of the rule it would break — "'payments/api' is a Component blueprint. Only an
environment blueprint requires dimensions of its slots."

`Environment` exists as a type because what an environment stands on — a namespace, a VPC, a cluster
— is real infrastructure that needs provisioning and belongs to no product team. Without the type it
would have to pass as a Resource of some system and appear in the catalog as though a team owned
it. Its consumer is `EnvironmentVersion.BlueprintVersionRef` in [Delivery](../delivery/README.md).

## An environment blueprint has two levels

An environment blueprint's version builds at two levels, `EnvironmentLevel` in `Lembos.Core` — the same two an
environment's work is about (`InstanceType.Foundation`, `Slot`). Its **foundation** is built once per environment by
the version's own `Tool` — the landing zone, the cluster. The version may carry a second tool, `SlotTool` — an
artifact and a tool of its own, taking and returning its own inputs and outputs — which builds its **slot level**,
once per slot on top of the foundation and reading it through `environment.outputs.*`: a namespace, say. With none,
the foundation alone is the whole of what each slot stands on. An input or an output is the tool's that builds its
level; everything else the version holds per level — a candidate source, a provider reading, a generated target — says
which, and a write that does not say is refused.

The slot level is inline rather than a second blueprint because it has no life of its own: it is versioned,
hashed and published with its version, and nothing else may reference it. Only an environment blueprint has levels.
A component's or a resource's version is built as one where it is placed: its one tool takes its inputs and returns its
outputs at no level, and writing one at a level is refused
([ADR005](../../architecture-decisions/adr005-delivery-model.md)).

## A version is applied with a tool

`BlueprintTool` is one record per `BlueprintToolType` — Terraform, OpenTofu or Helm — holding the artifact it builds
(`Source`), the build pinned, and the inputs and outputs of the level it builds. A module tool (`ModuleTool`) also says
where it keeps its `State`, what its module was read to need of providers (`Providers`), and which resource attributes
a drift check does not count (`DriftIgnores`). A chart's `HelmTool` has drift ignores of its own and no state, because
a chart reaches its cluster alone. A field one tool reads cannot be set, shown or carried along on another.

Every way of rebuilding a tool — another build pinned, another source, a new reading of its module, Terraform for
Helm — keeps its inputs and outputs. Switching to Helm drops what was read off the module. Unpinning a tool keeps
where its state lives; only saying another place moves it. Dropping an environment blueprint's slot level drops the
rows its slot tool held.

A tool's `Source` is a `BlueprintArtifactSource`, one record per type: a `GitSource` (a repository's URL at a ref) or an
`OciSource` (a registry, a package in it and a tag). Both may name a path inside the artifact and pin a digest. What
every type has is its `Address`, which a credential's prefix is matched against. A source is a value, and its written
coordinate, digest included, is part of the version's content hash.

`ToolAt(EnvironmentLevel?)` is the one place that picks a tool: a workload's own tool at no level, an environment
blueprint's `Tool` at `Foundation` and `SlotTool` at `Slot`. An author edits a tool's type, build and state, never
what was read off the artifact.

`TerraformState` is one record per backend, each holding only its own settings, and each answered by one type of
target: `PlatformState` (the default, kept by Lembos), `S3State`, `KubernetesState`, `AzureRmState` and `GcsState`.
The table and the rules are ADR011's
([A tool says where its state lives](../../architecture-decisions/adr011-execution-targets.md)). `Moves(kept)` says
whether keeping state as one record moves state kept as another: another backend, prefix or namespace does, a lock
does not.

Each tool says what it **runs under** — the state's key where a target keeps it; else the module's first
target, an unaliased provider before an aliased one; none for a module reaching no target; a chart's unaliased
`kubernetes` — and what it **needs** of an environment: that, and each credentialed provider its module was read to
reach, as `TargetKey`s. An environment answers them; the blueprint names keys, never accounts, so one version runs in
each environment's own.

A tool nobody pinned is made with its blueprint's declared tool type (`Blueprint.ToolType`) and no build, and is
applied with the build the platform runs by default. The declaration is the default for new tools, never a fallback
read when work is asked for, so a published version never changes tool because its blueprint's declaration did.

## A blueprint says what it builds that work is deployed into

`GeneratesTargets` lists the execution targets an environment blueprint's levels build — at most one per
type, each at the `EnvironmentLevel` that builds it — and maps each connection field its method gives a generated
target (`CredentialMethodRules.GeneratedFields`) to one reference, exactly. The generation builds the target's
connection from what those references read. Nothing else is guessed from output names. Only an environment blueprint
generates targets: a target is a place work is deployed into, which an environment is
([ADR011](../../architecture-decisions/adr011-execution-targets.md)).

| Level on the generation | Made when                            | May read                                                                                            |
|-------------------------|--------------------------------------|-----------------------------------------------------------------------------------------------------|
| `Foundation`            | the foundation reports what it built | `outputs.*`, `environment.outputs.*`, `environment.*`                                               |
| `Slot`                  | the slot level reports what it built | all of the above, `environment.slot.name`, and `environment.slot.dimensions.*` the version requires |

`outputs.*` is the generating level's own outputs — the slot level's, on a slot-level generation. A target the
foundation generates is shared by every slot, so it reads nothing of one. Every method is an exchange:
`EksIamTokenExchange` through an AWS account, `AksEntraTokenExchange` or `AksAdminCredentialExchange` through an Azure
subscription. So the only type generated is a Kubernetes cluster. A generated target stores no credential,
and is reached through the registered target its level was built in, which becomes its parent. Every
`environment.outputs.*` and `outputs.*` name a mapping reads must be declared by the output schema of the level that
produces it, checked at publish.

## Content versus observation

`Tool` and `SlotTool` (each with its source), the input and output rows, and what the version's type adds — what it
runs on, the targets it generates, its dimensions and fallbacks — are **content**, frozen at publish. A runtime
instance that pins this version must keep resolving to the same content.

`AvailabilityStatus`, `ResolvedDigest`, `CheckRequestedAt` and their timestamps are **observations**,
writable forever. A connection check writes them on a draft before it is published and on a published
version whenever somebody asks again, so guarding them the way content is guarded would make the check
useless. How an ask is set, answered and closed is ADR018's
([One check, many subjects](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).

`AvailabilityStatus` is the version's one answer, made from every level's fetch, and it is what publishing reads. Beside
it the version keeps what each level's fetch found on its own (`OwnArtifactAvailability`, `SlotArtifactAvailability`),
so a slot level that cannot be fetched never reads as the foundation failing. They are forgotten with the rest when a
draft is re-pointed (`ForgetAvailability`).

The same split holds on `ExecutionTarget` (`VerificationStatus`, `VerifiedAt`, `VerificationMessage`,
`CheckRequestedAt`) and on each `CredentialSourceAccess`, which carries the same four fields.

Two derived properties keep the distinction usable:

- `IsResolvable` — is this version *permitted*? (Published or Deprecated)
- `IsRunnable` — is it permitted *and* is its artifact actually there?

A published version whose artifact was deleted upstream is permitted and unusable. Reporting those as
one thing would make an upstream outage look like a governance decision. `Blueprint.LatestRunnable` is
what a consumer resolves to, so a version that cannot be fetched is never handed out.

`HasDigestMismatch` is true when a user pinned a digest and the check found a different one. The
artifact moved under a reference meant to be immutable, which is a supply-chain signal and the reason
pinning is offered.

A draft's **`SourceInterface`** is an observation too, kept outside the blueprint: what one level's module declares,
read by an inspect at one digest, and the asks waiting for an inspect. It is its own aggregate, one per version and
level, because the worker writes it in batches while the author edits the draft. It is never hashed, frozen or carried
into the next draft, and it goes with the version
([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).

What a module **needs of providers** is content, not staging: its `ModuleTool` holds its `ProviderReading` — the
requirements read, or why the module could not be read — with the source and digest it was read at. Only a finished
reading of the tool's current source writes it, never an author or an import; it is carried into the next draft and
frozen at publish. Each requirement is sorted again on every load by `TerraformProviderSources` in `Lembos.Core`, so it
is always the table's answer now
([A module says which providers it needs](../../architecture-decisions/adr011-execution-targets.md)).

## A credential is who the platform says it is, and what for

A `Credential` is an `Identity`, an `Origin` that says where it is declared and, for one registered in the Portal,
holds its secret, and what it may be used for. `Purposes` is derived from what it says:

- `SourceAccess` once it opens anything;
- `Directory` while the installation reads its directory with it;
- `ExecutionTarget` for a type a target authenticates with;
- `Notifications` while the installation's notifications go out through it (`uses:notifications`: a `SlackApp` or a
  `TeamsBot` posts them, and the mail relay offers them as email);
- `Mail` while the platform's mail leaves through it (`uses:mail`, only on an `SmtpRelay`);
- `Webhook` for a `SigningKey`, by its type.

A use asks for a purpose and is given only a credential that allows it.

`Credential` is abstract, with an entity per `CredentialType`, named after it — `HttpsTokenCredential`,
`AwsRoleCredential`, `SigningKeyCredential` and the rest — all in one table told apart by the `Type` column. A
credential is one type for its life, so each type is its own entity, holding its type's identity and whatever else only
that type has.

The `Identity` is a `CredentialIdentity`: one record per type, carrying only the fields that type reads, and the rules
the type decides — `Provider`, `HoldsSecret`, `CanFetch`, `CanReadDirectory`, `CanNotify`, `CanSendMail`,
`TargetMethod`. A field another type reads cannot be set on it, shown for it or left behind by a rotation, and a use
that needs an app's id is given a `GitHubAppIdentity` rather than a credential trusted to have one. It stays a value,
replaced whole by `Rotate`, which takes an identity of the same type. Each identity says where it was issued
(`Issuer`), which is where its own check presents it.

The types, grouped by provider:

| Provider   | Types                                                           |
|------------|-----------------------------------------------------------------|
| Git        | `HttpsToken`, `SshKey`                                          |
| GitHub     | `GitHubApp`                                                     |
| GitLab     | `GitLabToken`                                                   |
| Okta       | `OktaToken`                                                     |
| Microsoft  | `EntraApp`, `TeamsBot`, `AzureServicePrincipal`, `AzureAmbient` |
| AWS        | `AwsAccessKey`, `AwsRole`, `AwsAmbient`                         |
| Google     | `GcpServiceAccountKey`, `GcpImpersonation`, `GcpAmbient`        |
| Kubernetes | `KubeConfig`, `KubeToken`, `KubeClientCertificate`              |
| Cloudflare | `CloudflareApiToken`                                            |
| Slack      | `SlackApp`                                                      |
| Mail       | `SmtpRelay`                                                     |
| Webhook    | `SigningKey`                                                    |

Which target type takes which credential type is ADR011's table. Which types open sources, read the directory or post
notifications, and where each is asked, is ADR018's.

A **signing key** is the one type the platform generates rather than being given: made when a group adds a webhook, in
the namespace `webhooks`, owned by that group, and shown once
([ADR020](../../architecture-decisions/adr020-webhooks-and-the-event-catalog.md)). `SigningKeyCredential.Rotate` keeps
the key before it as its `Retiring` key for a day (`SigningKeyCredential.Overlap`), and the broker issues both until
then so each request is signed with both. Its issuer is the platform, which there is nobody to ask: it is never put to a
check (`CanBeChecked` is false), and the webhook it signs for says whether it works.

## A credential is asked of its issuer

`IdentityCheck` is a `CredentialIdentityCheck`: a child row every credential has, holding whether the system that issued
it still accepts it — `VerificationStatus`, `VerifiedAt`, `VerificationMessage`, `CheckRequestedAt` — as whom
(`AuthenticatedAs`: a login, an ARN, a service account) and until when (`ExpiresAt`, where the issuer says, as
Cloudflare does; kept only with an acceptance). It answers about the credential alone, whatever it is used for
and whether anything uses it yet; each use keeps its own answer about the place it is presented. Registering, declaring,
rotating, reconciling and checking a credential all ask it again; `RecordIdentityVerification` records the answer and
raises `CredentialVerificationChangedDomainEvent` with the purpose `Identity` only when it changes
([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).

## A credential's origin says where it is declared

A credential's `Origin` is a `CredentialOrigin` value, and each origin holds only what is true of it:

| Origin               | What it holds                                                                         | Changed by                      |
|----------------------|---------------------------------------------------------------------------------------|---------------------------------|
| `PortalOrigin`       | `Secret`, `ProtectedSecret` ciphertext — none for a type that proves nothing with one | Its owning group, in the Portal |
| `InstallationOrigin` | Nothing: its secret is in the platform's configuration, held in memory from there     | The start's `Reconcile` only    |

One the configuration declares (`Credential.Declare`) is named `platform/<name>` unless its entry names another
namespace, with an id derived from its configuration key (`DeclaredId`), so a change of namespace renames the same row.
Every edit but the start's is refused. A declaration of another type replaces the credential: the old entity goes and
one of the new type is declared under the same id, so whatever names it still names it.

An SSH credential always pins the host key its server must present, as a `SHA256:` fingerprint. The key
authenticates the platform to the host and says nothing about the host to the platform, so a credential that
pinned nothing would trust whatever answered for the address — and what it serves is a module or chart the execution
agent applies. The aggregate refuses to register or rotate one without the fingerprint, and the Worker refuses
to connect with a credential that carries none.

## An execution target is an entity of its type

`ExecutionTarget` is abstract, with an entity per `ExecutionTargetType`, all in one table told apart by the `Type`
column. A target is one type for its life, so each type is its own entity, holding its own type's connection and
whatever else only that type has.

| Type                | Entity                    | Connection fields                                                      | Only it holds  |
|---------------------|---------------------------|------------------------------------------------------------------------|----------------|
| `AwsAccount`        | `AwsAccountTarget`        | `AccountId`, `Partition`, `EmulatorUrl`, `UsePathStyle`                | `StateBucket`  |
| `AzureSubscription` | `AzureSubscriptionTarget` | `SubscriptionId`, `Cloud`, `EmulatorUrl`                               | `StateStorage` |
| `GcpProject`        | `GcpProjectTarget`        | `ProjectId`, `UniverseDomain`, `EmulatorUrl`                           | `StateBucket`  |
| `KubernetesCluster` | `KubernetesClusterTarget` | `ServerUrl`, `CertificateAuthority`, `Namespace`, `EmulatorUrl`, `Eks` |                |
| `CloudflareAccount` | `CloudflareAccountTarget` | `AccountId` (32 hexadecimal characters)                                |                |

The connection — where the target is — stays a value: said whole when a target is registered, corrected or rebuilt,
checked as one and compared as one. Its fields are columns of the target's row. Every type but Cloudflare has an
`EmulatorUrl`; no emulator stands in for Cloudflare. A cluster's `Namespace` is stored as `ClusterNamespace`, apart
from the namespace of the target's own name, and the API names it so.

`Eks` is an `EksCluster` — the cluster's name and the region its token is signed against — on a cluster an
environment blueprint generated on EKS. The region is the cluster's; an account has none
([ADR011](../../architecture-decisions/adr011-execution-targets.md)). `Aks` is an `AksCluster` — the cluster's name and
its resource group, stored as `AksClusterName` and `AksResourceGroup` — on one generated on AKS; the subscription is
its parent's. A cluster's `ServerUrl` may be left
unsaid when its credential names the cluster it was issued by.

Each state store is a `StateStore`, which says the one type of target that keeps it: an AWS account's S3
`StateBucket`, an Azure subscription's `AzureStateStorage`, a GCP project's `GcsStateBucket`. A target is registered
with one, and `SetStateStore` changes it; a target of another type refuses it, naming what it is and what keeps it. A
name left out is the platform's to give, and the store is made on first use. Azure and GCS stores require a location;
without one, state there is refused (ADR011).

**A cloud is not an emulator.** `Partition` (AWS), `Cloud` (Azure) and `UniverseDomain` (GCP) say which of the vendor's
separate clouds the target is in — GovCloud, Azure Government, a sovereign universe — each reached at its own
endpoints with every check on. `EmulatorUrl` is the one thing that relaxes a check: every client is pointed there, and
validation and TLS verification are turned off.

## An execution target's origin says how it came to be

Where a target came from is a value it holds, `Origin`, rather than a type of its own. A target of any type is
registered by hand; a Kubernetes cluster may instead be generated by the level that built it:

| Origin             | Fields                                                | Edited                                      |
|--------------------|-------------------------------------------------------|---------------------------------------------|
| `RegisteredOrigin` | `CredentialId`, `CredentialCloud`                     | by hand                                     |
| `GeneratedOrigin`  | `Parent`, `GeneratedBy`, `EnvironmentId`, `SlotName?` | never: it follows what its blueprint builds |

A registered target holds no secret. It names a `Credential` whose owner is its own owning group or an ancestor of it,
given the owner's ancestor chain, so a team's target uses its own credentials or one a group above it provides.
`Method` — how the platform authenticates — is the credential type's `TargetMethod`, kept on the target because which
methods a type of target accepts is the target's rule (`ExecutionTargetTypeRules.Allows`). A credential says the cloud
it was issued in (`CloudName`), and a target names only one of its own cloud; `CredentialCloud` keeps that cloud, since a
credential's never changes once issued.

A generated target names no credential: its `Method` is an exchange, and it is reached through its `Parent`'s
credential ([ADR011](../../architecture-decisions/adr011-execution-targets.md)). Every hand edit refuses it, saying to
change the blueprint or the environment instead.

The references to a credential or a parent are ids rather than foreign keys, as between aggregates elsewhere: what a
credential's removal or move would do to the targets naming it is refused by the command, which can say which targets
they are.

## A credential may read the directory

`Directory` is a `CredentialDirectoryUse`: a child row a credential the installation declares carries while
`platform:directory:credential` names it, set by `Reconcile` and only for a type that can read one — a GitHub App, an
Entra app, a GitLab or an Okta token. It holds what the last read found, as a source access row holds its check:
`VerificationStatus`, `VerifiedAt`, `VerificationMessage` and `CheckRequestedAt`, beside `LastReadAt` — when the roster
was last read whole — and `RosterSize`, how many people it listed. A failed read keeps both, so the page says since when
the directory has not been read.

## A credential opens every source under its prefixes

Each `CredentialSourceAccess` is one type of source a credential opens — a `SourceType` (Git or OCI) and its
`UrlPrefixes` — a child of the credential, created, changed and removed only through it, at most one per type. It is
not part of a blueprint version: a version's content is frozen, and a credential on it could never be rotated. It
carries the connection check's answer, because whether a token works is a question about the sources it is presented
to; and being a row of its own, recording that answer never conflicts with somebody editing the credential.

A source is fetched with the credential whose covering prefix is longest across every credential
(`Credential.MostSpecificFor`), at a path boundary — so a repository-specific credential is used instead of a shared
one that lists its organisation. `SourceAddress.Normalize` writes every address one way before comparing: trimmed,
without a trailing slash or `.git`, and git's short SSH form `git@host:path` as `ssh://git@host/path`. No prefix
belongs to two credentials, and a credential may not list a prefix another of its own covers.

## A tool declares its level's inputs and outputs as rows

The rules for rows, providers, limits, values and the environment contract are
[ADR014](../../architecture-decisions/adr014-input-provenance.md)'s. This page says where they live in the model.

The tool that builds a level holds its `Inputs` — one `InputDefinition` per input — and its `Outputs` — one
`OutputDefinition` per output — in the order an author reads them. A row is named by its name within its level. Rows
are content: writable only while the version is a draft, frozen when it is published, and read by the content hash.
The version asks `InputsAt`, `OutputsAt`, or `EveryInput` and `EveryOutput` with each row's level.

An input's `Bindings` say where it comes from: one `InputBinding` for the whole input, or one per member path. Each
binding names a `Provider` (`Spec`, `Environment`, or none), an answer (a `ValueExpression`), or both, and a binding
with neither is refused. An answer with no provider is closed; a provider beside an answer makes it a default that
side may move. `SupplyAt` says whether a side may write a value at a path.

An input's `Limits` narrow the tool's type and never widen it. `CheckedTypeSchema` is the type with each limit written
in, and every value check asks it; `InputLimits.Problems` refuses a limit the type cannot take.

An `OutputDefinition` carries its type and its `OutputSource`: `OwnOutput` for one the tool publishes itself, or
`ReferenceOutput`, `TemplateOutput`, `SecretOutput` or `ExtractOutput` for one the platform reads after the apply. A
chart publishes no outputs itself, so every output of a chart is one the platform reads. An environment blueprint may also leave an output to each environment version to
declare (`DeclaredOutput`).

Each row is a value with one constructor that holds its rules, stored inside its tool's record and read back through
that constructor, so every rule is asked again on load.

## Who supplies a value and how it is expressed are different questions

*Who may supply it* is fixed and belongs to the blueprint. *How the value is expressed* is chosen per
value. One row carries both halves because they answer one question together.

A value is a `ValueExpression`, a record per case — `LiteralExpression`, `ReferenceExpression`, `TemplateExpression`,
`DerivationExpression`, `SecretExpression` — wherever it is supplied: the answer of an `InputBinding` on the blueprint,
an `InputValue` on a spec or environment version. The API reads it as an interface with a type per case and takes it
as a `@oneOf` input with one member per case (ADR009).

`InputDefinition.MaySupply(InputProvider.Spec)` picks the inputs the spec side is asked for, so the rows are the
contract and the spec matches them. The reference vocabulary is closed (`ValueVocabulary`), so a reference is checked
for shape when a row is written. An input cannot read a configuration key (ADR014).

## An override must still hold in every environment

**Where an input's answer reads something that differs per environment, a literal override is refused
unless the input's type closes the values it may take — an `enum` or a `const`. A reference or a template
is always allowed.**

A literal written over a value that reads the environment resolves to one answer everywhere, where the default
resolved to a different answer per environment. `small` stays true in every environment, because the module
reinterprets it; `payments.prod.example.com` written over an `ingress.host` template is right in one environment only.
The rule binds member by member, and "differs per environment" is a property of the reference:

| Varies per environment                                                                          | Does not                                            |
|-------------------------------------------------------------------------------------------------|-----------------------------------------------------|
| `environment.outputs.*`, a dependency's outputs, `environment.*` (its slot with it), `target.*` | `artifact.*`, `component.*`, `resource.*`, `spec.*` |

`InputDefinition.EnvironmentBoundPaths` is the one implementation, used by both the publish check and the
editor. A field an author can fill and the server will always refuse is worse than no field at all.

## Reference roots

The roots and what each answers are ADR014's ([Each root is the thing it reads](../../architecture-decisions/adr014-input-provenance.md)).
Which names a blueprint of a given type may read at a given level is `ValueVocabulary.For`, and the aggregate refuses
a row reading anything else. A target mapping reads one more root, `outputs.*`, the generating level's own outputs. It
is not an input root, because an input is resolved before its tool produces anything.

## An environment publishes outputs, and a blueprint reads them

`environment.outputs.*` resolves against values **declared** on the `EnvironmentVersion` and values **produced** by a
level's tool and recorded on the `EnvironmentInstance` — the content-versus-observation split
[ADR004](../../architecture-decisions/adr004-versioned-building-blocks.md) draws.

A component or resource version names the environment blueprints it runs on (`RunsOn`) — blueprints, not versions.
What it may read is their `EnvironmentContract`: the outputs every one publishes at its latest runnable version, and
the `Dimensions` every one requires of its slots. The contract is built from other aggregates, so the application
layer assembles it and refuses a read outside it when an input is written, when the set is named, and at publish.

An environment blueprint version requires `Dimensions` of every slot, and declares `OutputFallbacks` for names it
stopped publishing. Both are carried into the next draft. The rules are ADR014's.

## `Environment` is a provider of environment blueprints only

The aggregate refuses `Environment` on a component's or a resource's input — when one is written, when a provider is
set, and at publish for content copied from an older version. The reason, N blueprints × M environments, is ADR014's.
An environment blueprint's own inputs may be left to the environment: its environment versions answer the
foundation's, and each slot the slot level's.

`WorkloadBlueprintVersion.EnvironmentOutputNames` and `EnvironmentFit` answer "is this blueprint usable in this
environment", against the environment blueprint version the environment pins
([Delivery](../delivery/structural-model.md)).

## Artifacts are identified by digest

`Artifact.Digest` is the identity; `Tag` is convenience only and never used to resolve what to deploy.
Tags move, and the claim worth making is that the bytes promoted to production are the bytes that
passed staging. `Coordinate` renders `repository@digest` for that reason.

`Artifact` is not versioned through `VersionEntity`. It has no versions — it *is* one, immutable by
construction because its identity derives from its content. Two builds producing different bytes are
two Artifacts.

Signature and SBOM attestations are recorded after publication, because signing and SBOM generation
usually finish after the image is pushed. An artifact must not be unrecordable because its
attestations arrive a minute later.

`ArtifactStatus` separates a decision from an observation:

- **Quarantined** — blocked by decision: a disclosed CVE, a leaked credential, a bad build.
- **Unavailable** — no longer retrievable, as observed: garbage-collected, repository removed.

A retention policy deleting an old image should not read as a security finding.

## Capabilities make binding scale

`ExecutionTarget.Capabilities` is an open set of qualitative claims a target advertises — `pci-dss`, `gpu` — replaced
whole by `ReplaceCapabilities`. An `EnvironmentVersion` in [Delivery](../delivery/README.md) lists the claims every
target hosting it must advertise (`RequiredCapabilities`). A capability never chooses a target: an environment names
its targets by key, and an instance binds them when it is built
([ADR011](../../architecture-decisions/adr011-execution-targets.md)). Whether a target can run a blueprint at all is
derived from its type and the tool, never declared.

`IsAcceptingWork` is separate from being named. A draining target stays named wherever it is bound, because a binding
is never derived again, but tool work refuses it, saying it is draining rather than gone: the fixes differ. A target
that starts draining raises `ExecutionTargetDrainingDomainEvent`; moving what is bound there is a person's act ([LEP 0001](../../../leps/0001-deferred-capability-register/README.md)).

---

← [Infrastructure — Domain Model](./README.md) · [Domain index](../README.md) · [Infrastructure — Lifecycle](./lifecycle.md) →
