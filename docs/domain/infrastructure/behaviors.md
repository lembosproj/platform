# Infrastructure — Behaviors

## Draft a version, check it, publish it

A version comes to exist only as a draft, and is published only once a connection check has found its
artifact ([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)). A broken
artifact is found by the check rather than by a deployment that has already been accepted.

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Blueprint
    participant Worker as Connection check (worker)

    PlatformTeam->>Blueprint: DraftNewVersion("2.0.0", source, tool, inputs, outputs)
    Blueprint-->>Blueprint: raise BlueprintVersionCheckRequestedDomainEvent — dispatched
    Worker->>Worker: fetch every level's artifact, as tool work would
    Worker->>Blueprint: RecordVersionAvailability(versionId, Available, digest, checkedAt, own, slot)
    PlatformTeam->>Blueprint: PublishVersion(versionId, publishedBy)
    Blueprint->>Blueprint: EnsureVersionPublishable — ReadinessOf(version) withholds nothing
    Blueprint-->>Blueprint: raise BlueprintVersionPublishedDomainEvent(versionTag, source)
    Note over Blueprint: only now can a spec or environment version pin it
```

`EnsureVersionPublishable` refuses exactly what `ReadinessOf(version)` withholds. That is the same reading a version
page and the `readiness` field show before anyone presses Publish (ADR017), per section, titled as the page's cards
(`BlueprintSections`):

- **The artifact.** Pending while no check has answered for it. Blocked when the check found anything but `Available`,
  or a digest other than the pinned one. For `Unauthorized`, the reading says that a credential opening it would let it
  be fetched.
- **Each tool** — the version's own, and an environment blueprint's slot tool. A Terraform tool keeping its state in
  the cluster its own blueprint builds is blocked, and so is an input reading `target.*` where the tool runs under no
  target. A tool with no build pinned is a caution. Each input and output is asked again. A Terraform tool's
  **providers** are ready when the platform configures each one from a target or it needs none, blocked when nothing
  it reaches configures one, pending while they were read from a source the tool no longer names, and a caution when
  they have not been read or could not be. A module that needs `azurerm` and reads no `instance.marks` is a caution
  too: what it makes would carry no instance mark, since `azurerm` takes no tags for every resource (ADR005).
- **What only the version's type holds** — each fallback and required dimension.
- **What only other blueprints can say**, which the application adds under the same sections: reads outside the
  environment contract, and a generated target reading what its level does not declare.

Every withholding item is named in one refusal, blocked ones first.

Provenance is checked at the same transition, not at construction. A draft is where a schema is still being
written, and refusing to save a half-annotated one would stop an author on the way to a shape that is fine.
Every problem is reported together, so an author fixes them all in one pass.

`RecordVersionAvailability` records the version's one answer, made from every level's fetch, and beside it what each
level's fetch found (`own`, `slot`). Only a change to the one answer raises
`BlueprintVersionAvailabilityChangedDomainEvent`; a level's answer that changes alone is saved, and the blueprint's page
reads it again.

A draft is re-pointed by a source proposed for its own tool or its slot tool, which becomes the tool's source once a
check finds it (`RecordDraftSourceCheck`), or one saved unchecked (`SaveDraftSourceUnchecked`); either asks for the
whole version to be checked again where it is not already known to be found. Amending only a row keeps the answer.

A component's or a resource's draft says what its drift check does not count, in its tool's words
(`SetDraftDriftIgnores`, [ADR005](../../architecture-decisions/adr005-delivery-model.md)): the whole list, in place of
the one it had. A chart's rule names an object type, one object of it or every one, and fields as JSON pointers. A
module's rule names a resource type, one resource of it by address or every one, and attributes as `ignore_changes`
names them. Two rules for one object or resource, and one tool's rules on a draft applied with the other, are refused.
An environment blueprint's draft has no such list, since its levels are not checked for drift. The list is part of the
version's content.

## Ask for a check again

```mermaid
sequenceDiagram
    actor Operator
    participant Subject as Blueprint / ExecutionTarget / Credential
    participant Check as CheckConnectionWorkflow
    participant Worker as Connection check (worker)

    Operator->>Subject: RequestVersionCheck(versionId) / RequestCheck()
    Subject-->>Subject: CheckRequestedAt = now#59; raise …CheckRequestedDomainEvent
    Subject->>Check: made from the subject unless one runs#59; attempt 1 and a group execution per group
    Check-->>Worker: WorkflowAttemptStartedDomainEvent — dispatched
    Worker->>Subject: RecordVersionAvailability / RecordVerification(status, message, step)
    Subject-->>Subject: the asks up to the check's making settled#59; …ChangedDomainEvent only if the answer changed
    Worker->>Check: the step completed with the same answer#59; its last group ends the attempt
    Check->>Subject: CloseCheckRequests(up to the check's making)#59; …CheckRequestClosedDomainEvent if one stood
```

A check is a workflow ([Automation](../automation/README.md)): its groups and steps are laid out from the subject when it
is asked for, one runs at a time per subject, and an ask made while one runs outlives its answer and makes the next.
An ask the ended check could not answer is closed with it, so `CheckRequestedAt` stands only while an answer is on its
way. Every check is read as work in its subject's Activity —
an execution target's, a credential's, and a blueprint's for the checks of its versions and the readings of their
sources — with what it found in a few words (`answer`), for a reader who also holds the subject's read permission
([Automation](../automation/structural-model.md)).

Real work answers too: tool work records on its execution target what reaching it found, and a fetch records on the
credential it was issued, for the type of source it opened, whether the host accepted it — only what the work proves,
never a failure that is not the connection's (ADR018).

Asking is never refused while a check is outstanding: two checks converge on the same answer, and refusing would leave
a subject whose check was lost with no way to ask again. A decommissioned execution target refuses, because there is
nothing left to check. The check is made from the fleet that would use the subject, on a queue that fleet's tool work
does not hold, so it answers while a plan or an apply is in flight; only a changed answer raises an event.

## Import a draft's rows from its source

```mermaid
sequenceDiagram
    actor Author
    participant Interface as SourceInterface (version, level)
    participant Blueprint
    participant Worker as Inspect (worker)

    Author->>Interface: ImportBlueprintDraftInterface(inputs | outputs) — RequestImport(source), which asks for a reading
    Interface->>Worker: an inspect of the level, made by the StartInspect trigger
    Worker->>Interface: RecordSourceInterface — Begin, Append × n batches, Finish with the last
    Interface-->>Blueprint: last batch: SourceInterfaceImport.Apply — Add/Update/RemoveDraftInput(s) or Output
    Worker-->>Interface: the inspect's import step reports what it did, or why nothing#59; its end closes the asks
```

The rows of the type asked for become exactly the module's; who provides each is kept wherever the new type still
has the place, each limit wherever the new type still takes it, and a newly declared input or member starts as the
spec's. A source the inspect could not fetch, an unreadable module, a source changed while it was read, or a refusal by
the draft's own rules ends the import with the reason instead — so the sheet that asked always hears back (ADR018). A
check that finds a draft's artifact asks for a reading too, so a draft's interface is read without anyone importing
([Automation](../automation/behaviors.md)).

Between imports, `GetToolComparisonQuery` says how each row stands to the module, from a finished reading of the
level's current source: the same, different and in what, not in the module, or declared and not taken. A reading of
any other source compares nothing.

## Ingest an artifact from CI

This is the platform's post-CI entry point: the orchestrator is told a new image exists and decides
what to do with it.

```mermaid
sequenceDiagram
    participant CI as CI pipeline
    participant Handler as Command handler
    participant Repo as IArtifactRepository
    participant Artifact

    CI->>Handler: image pushed (component, repository, digest, tag, commit, buildRef)
    Handler->>Repo: GetByDigestAsync(repository, digest)
    alt already ingested for this component
        Repo-->>Handler: existing artifact — idempotent, its id is the answer
    else already ingested for another component
        Handler-->>CI: refused, naming the component that holds it
    else new
        Handler->>Artifact: new Artifact(componentRef, repository, digest, tag, provenance, ownerId)
        Artifact-->>Artifact: raise ArtifactPublishedDomainEvent
    end
```

Lookup by digest makes ingestion idempotent. CI can retry a push or re-run a workflow, and the same digest
resolves to the same Artifact rather than creating a second record of identical bytes; the first
registration's provenance stands. The owner defaults to the component's owner, because a pipeline knows the
component it built and not the platform's group ids. The CI integrations in `src/Integrations` are the callers
this shape is for.

## Record attestations as they land

```mermaid
sequenceDiagram
    participant Signer as Signing job
    participant SbomJob as SBOM job
    participant Artifact

    Signer->>Artifact: RecordSignature("cosign://…", modifiedBy)
    Artifact-->>Artifact: raise ArtifactAttestationRecordedDomainEvent("signature")
    SbomJob->>Artifact: RecordSbom("spdx://…", modifiedBy)
    Artifact-->>Artifact: raise ArtifactAttestationRecordedDomainEvent("sbom")
    Note over Artifact: Provenance.IsSigned and HasSbom now feed<br/>PolicyFact.ArtifactIsSigned / ArtifactHasSbom
```

## Quarantine an artifact

```mermaid
sequenceDiagram
    actor Security as Security team
    participant Artifact

    Security->>Artifact: Quarantine("CVE-2026-1234", modifiedBy)
    Artifact-->>Artifact: raise ArtifactQuarantinedDomainEvent
```

Raised because anything currently running the artifact may need replacing, which nothing learns from an
audit query. Nothing reacts to it yet: the artifact's page lists what runs it, and replacing or rolling it back
is work a person asks for ([LEP 0001](../../../leps/0001-deferred-capability-register/README.md)).

## Registering an execution target

A **registered** `ExecutionTarget` is an explicit organizational act — an account is a fact someone
signed a contract and holds the credential for, not an output of a Terraform apply. What the platform's work
*builds* inside one — a cluster — is generated instead (next section), and names no credential of its own.

`ExecutionTarget.Register` makes the entity of the connection's type — an `AwsAccountTarget` for an AWS account's
connection — with a `RegisteredOrigin`. It names a `Credential` of a type its type takes, owned by its owner or an
ancestor, given the owner's ancestor chain. A state store is taken only by the type that keeps it: a state bucket by an
AWS account or a GCP project, state storage by an Azure subscription. `RegisterExecutionTargetCommand` takes its
connection as a member named for its type, with its state store inside, and its credential as `{ existing }`, the id
of one it names, or `{ new }`, which it registers in the same command, owned by the target's owner. Only a caller who
may also write credentials can send `{ new }`. `UpdateExecutionTargetConnectionCommand` takes a member of the target's
own type.

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Target as ExecutionTarget

    PlatformTeam->>Target: ExecutionTarget.Register(name, connection, credential, ownerChain, ownerId, ...)
    Target-->>Target: raise ExecutionTargetRegisteredDomainEvent(capabilities)
    Target-->>Target: raise ExecutionTargetCheckRequestedDomainEvent — dispatched
    Note over Target: now nameable in an EnvironmentVersion's Targets<br/>or a SlotDefinition's, validated at publish
```

Registering asks for a connection check. So do `UpdateConnection`, `ChangeCredential`, `Generate`, `SyncGenerated`, an
Azure subscription's `SetStateStorage` and a GCP project's `SetStateBucket`, whose checks read the state store. Each of
them also clears the previous answer, since it described a connection the target no longer has. Rotating or checking
the credential a target names asks each target in service that names it, too.

The target's type is its connection's, fixed for its life: `UpdateConnection` and `SyncGenerated` refuse a connection
of another type. `UpdateConnection` also takes what stands on the target (`TargetUse`), and refuses a connection naming
another place (`NamesSamePlaceAs`) while anything does; a change to how the same place is reached is always taken
(ADR011). A generated target refuses every hand edit ([Lifecycle](./lifecycle.md)). A failed check does not stop a target being used: an
account is often registered before the trust or network path it needs exists.

`ChangeExecutionTargetOwnerCommand` refuses an owner the target's credential does not reach, and
`IssueExecutionTargetSessionCommand` asks again at every session — for a generated target, of its parent's credential
— before the broker reads the secret. Each session is audited on the target (`execution-target-session-issued`) and on
the credential (`credential-issued`).

## Generating an execution target

An environment blueprint's `GeneratesTargets` is materialised when the level that completes it reports what it
built: the foundation's or a slot's group reading what its level published (ADR012). Each field is read from the levels'
recorded outputs and the environment's context, and the generation builds the target's connection from them, with
its parent's emulator, which the exchange runs against. A field none of them produced leaves the target unmade
rather than half-made. The exchanges are `EksIamTokenExchange` through an AWS account and `AksEntraTokenExchange` or
`AksAdminCredentialExchange` through an Azure subscription, so the target generated is always a Kubernetes cluster.

```mermaid
sequenceDiagram
    participant Level as Instance step group (foundation / slot)
    participant App as GeneratedTargetResolver
    participant Parent as Registered target (AwsAccount)
    participant Target as ExecutionTarget (GeneratedOrigin)

    Level->>App: reported built, with outputs
    App->>App: TargetGeneration.Connect(context, parent's connection) — every field, or none
    alt no target yet for (generatedBy, environment, slot, type, parent)
        App->>Target: ExecutionTarget.Generate(..., parent, generatedBy, environmentId, slotName)
        Target-->>Target: raise ExecutionTargetGeneratedDomainEvent
    else already generated
        App->>Target: SyncGenerated(connection)
        Target-->>Target: raise ExecutionTargetGeneratedConnectionChangedDomainEvent, if it moved
    end
    Note over Target: capabilities copied from Parent#59;<br/>credential = Parent's session, exchanged by the broker
```

An instance step group's first step then works out where its tool goes, by the key the tool runs under — a module
the target it keeps its state in or reaches first, or none where it reaches nothing and Lembos keeps its state; a chart
the slot's cluster — preferring, for a cluster the environment's blueprint builds, the slot level's generated one, then
the foundation's, each reached through the slot's own account. `ToolTargetResolver` decides it, with a target for each
provider configuration its module needs, and the step's report records them (`ExecutionTargetRef`, and the providers
of its `ModuleContext`). A session names a workflow step: for an instance step group, it is issued only on a target
its first step recorded and while the group is going; for a check, only while the check of the target is running.

## Change a target's capabilities

```mermaid
sequenceDiagram
    actor PlatformTeam as Platform team
    participant Target as ExecutionTarget

    PlatformTeam->>Target: ReplaceCapabilities(["hardened-runtime"], modifiedBy)
    alt set unchanged
        Target-->>PlatformTeam: no event
    else changed
        Target-->>Target: raise ExecutionTargetCapabilitiesChangedDomainEvent
    end
```

Removing a capability can leave an environment that requires it bound to a target that no longer claims it.
Nothing reacts when the set changes; a reaction is deferred
([LEP 0001](../../../leps/0001-deferred-capability-register/README.md)).

## Register a credential, and say what it opens

```mermaid
sequenceDiagram
    actor Team
    participant Credential
    participant Worker as Connection check (worker)

    Team->>Credential: Credential.Register(name, identity, secret, ownerId, ...)
    Credential-->>Credential: raise CredentialRegisteredDomainEvent
    Team->>Credential: ReplaceSourceAccess(sourceType, urlPrefixes)
    Credential-->>Credential: raise CredentialSourceAccessChangedDomainEvent, CredentialCheckRequestedDomainEvent
    Worker->>Worker: present it to the sources it opens, with the first request
    Worker->>Credential: RecordSourceAccessVerification(sourceType, status, message, checkedAt)
```

The handler refuses a prefix another credential already opens. `ReplaceSourceAccess` changes what a credential opens
for one type of source and leaves its secret; given no prefixes, it stops opening that type. `Rotate` replaces the
identity and the secret together. Both clear the previous answers and ask for a check. `Remove` records the
credential's going, and the caller deletes the row and what it opens with it: sources it covered fall to the next
most specific credential, or are fetched anonymously.

A credential the installation declares is reconciled on every start instead (`InstallationCredentials`):
`Credential.Declare` the first time, `Reconcile` after, and `Undeclare` when its entry goes. A check is asked for every
time, since its secret is in the configuration and cannot be compared. A declaration of another type is `Undeclare` and
`Declare` under the same id, since a credential is one type for its life. Every Portal edit refuses it
(`EnsureManagedHere`). Before it is reconciled, each Portal credential opening one of its prefixes gives that prefix up
(`YieldTo`), recording which declared credential took it; a Portal credential holding its name stops the start instead.

Every credential is also asked of its issuer, whatever it is used for. The check workflow asks for what to present
with `issueCredentialForIdentityCheck`, and records the answer with `RecordCredentialIdentityCheckCommand`. Where each
type is asked, and which the Orchestrator answers itself so the secret never leaves it, is ADR018's issuer table.

A **signing key** is not registered. `AddGroupWebhookCommand` makes it, `RotateWebhookSigningKeyCommand` replaces it
through `SigningKeyCredential.Rotate`, and `RemoveGroupWebhookCommand` removes it with its webhook
([Automation](../automation/behaviors.md)). The credential's own commands refuse it, for the reasons ADR018 gives, and
the webhook's foreign key to it is restricted besides.

A credential is obtained by purpose, each through its own operation under the permission of the use it serves
— `issueSourceCredential`, `issueDirectoryCredential`, `issueChatCredential`, `issueMailRelay`,
`issueWebhookSigningKey` — and the Orchestrator picks it, never the caller. Issuing goes through `ICredentialBroker`,
which asks again whether the credential allows that use before it reads the secret. What each operation issues is
ADR018's ([Every credential is asked of its issuer](../../architecture-decisions/adr018-connection-checks-and-source-access.md)).
`RecordDirectoryReadCommand` records what a sync or a check found on the directory's credential, and raises a
verification change only when the answer changes.

## Domain event catalog

`WorkflowTriggerMap.For` decides which events start work (see ADR007). Here, those are the three `…CheckRequested`
events and the two `SourceInterface…Requested` events.

| Event                                                  | Raised by       | Trigger                                                                   |
|--------------------------------------------------------|-----------------|---------------------------------------------------------------------------|
| `BlueprintCreatedDomainEvent`                          | Blueprint       | constructor                                                               |
| `BlueprintRenamedDomainEvent`                          | Blueprint       | `Rename`                                                                  |
| `BlueprintDescriptionChangedDomainEvent`               | Blueprint       | `UpdateDescription`                                                       |
| `BlueprintToolTypeChangedDomainEvent`                  | Blueprint       | `ChangeToolType`; publishing a version on the other module tool           |
| `BlueprintVersionPublishedDomainEvent`                 | Blueprint       | `PublishVersion`                                                          |
| `BlueprintVersionStatusChangedDomainEvent`             | Blueprint       | version status transitions                                                |
| `BlueprintVersionAvailabilityChangedDomainEvent`       | Blueprint       | `RecordVersionAvailability`, on change                                    |
| `BlueprintVersionCheckRequestedDomainEvent`            | Blueprint       | draft, source proposed or saved unchecked, ask                            |
| `BlueprintVersionCheckRequestClosedDomainEvent`        | Blueprint       | `CloseVersionCheckRequests`, when an ask stood                            |
| `BlueprintVersionAmendedDomainEvent`                   | Blueprint       | a draft's section saved                                                   |
| `BlueprintVersionProvidersReadDomainEvent`             | Blueprint       | `RecordDraftProviders`, on change                                         |
| `BlueprintVersionDiscardedDomainEvent`                 | Blueprint       | `DiscardDraftVersion`                                                     |
| `BlueprintDeprecatedDomainEvent`                       | Blueprint       | `Deprecate`                                                               |
| `BlueprintArchivedDomainEvent`                         | Blueprint       | `Archive`                                                                 |
| `BlueprintRestoredDomainEvent`                         | Blueprint       | `Restore`                                                                 |
| `ExecutionTargetRegisteredDomainEvent`                 | ExecutionTarget | constructor                                                               |
| `ExecutionTargetRenamedDomainEvent`                    | ExecutionTarget | `Rename`                                                                  |
| `ExecutionTargetDescriptionChangedDomainEvent`         | ExecutionTarget | `UpdateDescription`                                                       |
| `ExecutionTargetStateBucketChangedDomainEvent`         | ExecutionTarget | `SetStateBucket`, an AWS account's or a GCP project's                     |
| `ExecutionTargetStateStorageChangedDomainEvent`        | ExecutionTarget | `SetStateStorage`                                                         |
| `ExecutionTargetCredentialChangedDomainEvent`          | ExecutionTarget | `ChangeCredential`, on change                                             |
| `ExecutionTargetCheckRequestedDomainEvent`             | ExecutionTarget | register, generate, change, ask                                           |
| `ExecutionTargetCheckRequestClosedDomainEvent`         | ExecutionTarget | `CloseCheckRequests`, when an ask stood                                   |
| `ExecutionTargetVerificationChangedDomainEvent`        | ExecutionTarget | `RecordVerification`, on change                                           |
| `ExecutionTargetCapabilitiesChangedDomainEvent`        | ExecutionTarget | `ReplaceCapabilities`, on change                                          |
| `ExecutionTargetDrainingDomainEvent`                   | ExecutionTarget | `SetDrainingStatus`                                                       |
| `ExecutionTargetActivatedDomainEvent`                  | ExecutionTarget | `SetActiveStatus`                                                         |
| `ExecutionTargetDecommissionedDomainEvent`             | ExecutionTarget | `Decommission`                                                            |
| `ExecutionTargetGeneratedDomainEvent`                  | ExecutionTarget | `Generate`                                                                |
| `ExecutionTargetGeneratedConnectionChangedDomainEvent` | ExecutionTarget | `SyncGenerated`, on change                                                |
| `ExecutionTargetRemovedDomainEvent`                    | ExecutionTarget | `RemoveGenerated`, with the level that generated it                       |
| `CredentialRegisteredDomainEvent`                      | Credential      | `Register`                                                                |
| `CredentialDeclaredDomainEvent`                        | Credential      | `Declare`                                                                 |
| `CredentialDeclarationChangedDomainEvent`              | Credential      | `Reconcile`, on change                                                    |
| `CredentialPrefixesYieldedDomainEvent`                 | Credential      | `YieldTo`                                                                 |
| `CredentialRenamedDomainEvent`                         | Credential      | `Rename`                                                                  |
| `CredentialDescriptionChangedDomainEvent`              | Credential      | `UpdateDescription`                                                       |
| `CredentialSourceAccessChangedDomainEvent`             | Credential      | `ReplaceSourceAccess`, on change                                          |
| `CredentialRotatedDomainEvent`                         | Credential      | `Rotate` / `SigningKeyCredential.Rotate`                                  |
| `CredentialRemovedDomainEvent`                         | Credential      | `Remove`                                                                  |
| `CredentialCheckRequestedDomainEvent`                  | Credential      | register, declare, open, change, rotate, ask                              |
| `CredentialCheckRequestClosedDomainEvent`              | Credential      | `CloseCheckRequests`, when an ask stood                                   |
| `CredentialVerificationChangedDomainEvent`             | Credential      | a recorded verification, on change; notified (ADR019), published (ADR020) |
| `CredentialDirectoryUseChangedDomainEvent`             | Credential      | `Reconcile`, when the directory starts or stops reading with it           |
| `CredentialNotificationsUseChangedDomainEvent`         | Credential      | `Reconcile`, when notifications start or stop going out through it        |
| `CredentialMailUseChangedDomainEvent`                  | Credential      | `Reconcile`, when the platform's mail starts or stops leaving through it  |
| `SourceInterfaceReadingStartedDomainEvent`             | SourceInterface | `Begin`                                                                   |
| `SourceInterfaceReadDomainEvent`                       | SourceInterface | `Finish`                                                                  |
| `SourceInterfaceUnreadableDomainEvent`                 | SourceInterface | `MarkUnreadable`                                                          |
| `SourceInterfaceImportRequestedDomainEvent`            | SourceInterface | `RequestImport`                                                           |
| `SourceInterfaceReadRequestedDomainEvent`              | SourceInterface | `RequestReading`, when a check finds a draft's artifact                   |
| `SourceInterfaceReadRequestClosedDomainEvent`          | SourceInterface | `CloseReadRequests`, when an ask stood                                    |
| `ArtifactPublishedDomainEvent`                         | Artifact        | constructor                                                               |
| `ArtifactAttestationRecordedDomainEvent`               | Artifact        | `RecordSignature` / `RecordSbom`                                          |
| `ArtifactQuarantinedDomainEvent`                       | Artifact        | `Quarantine`                                                              |
| `ArtifactReleasedFromQuarantineDomainEvent`            | Artifact        | `ReleaseFromQuarantine`                                                   |
| `ArtifactBecameUnavailableDomainEvent`                 | Artifact        | `MarkUnavailable`                                                         |

---

← [Infrastructure — Lifecycle](./lifecycle.md) · [Domain index](../README.md) · [Delivery — Domain Model](../delivery/README.md) →
