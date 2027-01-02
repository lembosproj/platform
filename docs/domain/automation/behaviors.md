# Automation — Behaviors

## Workflows

### Check a subject's connection

```mermaid
sequenceDiagram
    participant Subject as ExecutionTarget / Credential / BlueprintVersion
    participant Trigger as StartConnectionCheck (Orchestrator)
    participant Check as CheckConnectionWorkflow
    participant Worker as CheckConnectionWorkflow (worker)
    participant Progress as WorkflowProgress (Orchestrator)

    Subject->>Trigger: …CheckRequestedDomainEvent
    Trigger->>Check: For(subject): attempt 1, a group execution per group — unless one runs
    Check->>Worker: WorkflowAttemptStartedDomainEvent
    Worker->>Worker: StartWorkflowStep, then the step's work on its fleet
    Worker->>Subject: Record…(answer, step) — the answer, and the step completed with it
    Worker->>Worker: MarkWorkflowStepInactive(why) for a step the work did not reach
    Worker-->>Progress: GroupExecutionEndedDomainEvent
    Progress->>Check: EndAttempt once the last group ended
    Check-->>Trigger: WorkflowAttemptEndedDomainEvent — an ask made meanwhile makes the next check
```

| Method / command                            | Invariant                                                                                                                                                              |
|---------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `CheckConnectionWorkflow.For`               | A group per thing the subject has to be asked then; nothing for a version that names no artifact yet                                                                   |
| `StartConnectionCheckCommand`               | Nothing while a check of the subject runs, nor for an ask the latest check was made for                                                                                |
| `Workflow.Retry`                            | Refused while an attempt runs, after one succeeded or was superseded, and for an abandoned release                                                                     |
| `Workflow.EndAttempt`                       | Once per attempt; a second ending keeps the first                                                                                                                      |
| `GroupExecution.CompleteStep`               | The report is of the step's own type; the same report twice changes nothing                                                                                            |
| `GroupExecution.MarkStepInactive`           | Needs a reason, and the step stays                                                                                                                                     |
| `GroupExecution.WaitStep`                   | A reached step only; says what it waits on, and the same twice changes nothing                                                                                         |
| `GroupExecution.WaitForDependency`          | A release's destination only; records what it waits for until the step moves otherwise; tells the release's owners when it starts to wait for something nothing builds |
| `GroupExecution.StartStep` / `CompleteStep` | Its group reached, and every step it names passed                                                                                                                      |
| `GroupExecution.InterruptStep`              | A running step only; pending again, counted, and keeps when its next try is due until it starts again or ends                                                          |
| `WorkflowGraph.Advance`                     | Reaches a group once every group before it passed; cancels it, with why, once one cannot                                                                               |
| `Record…` with a step                       | The step is of a check of that subject; it settles the subject's asks made up to the check, and completes the step                                                     |
| `IssueExecutionTargetSession`               | For a step of a check of the target whose attempt still runs                                                                                                           |

### Inspect a draft level's source

```mermaid
sequenceDiagram
    participant Asker as Check / ImportBlueprintDraftInterface
    participant Reading as SourceInterface
    participant Trigger as StartInspect (Orchestrator)
    participant Inspect as InspectModuleWorkflow / InspectChartWorkflow
    participant Worker as InspectWorkflow (worker)

    Asker->>Reading: RequestReading() / RequestImport(kinds)
    Reading->>Trigger: SourceInterfaceReadRequested / ImportRequested
    Trigger->>Inspect: For(reading, tool): fetch, read, record, import — unless one runs
    Inspect->>Worker: WorkflowAttemptStartedDomainEvent
    Worker->>Reading: RecordSourceInterface(part n of N) — fetch and read with every part, a batch of rows with each
    Reading-->>Inspect: the last part finishes the reading, and the import step reports what it did
    Inspect-->>Reading: the attempt's end closes the asks it was made for
```

| Method / command                    | Invariant                                                                                                                |
|-------------------------------------|--------------------------------------------------------------------------------------------------------------------------|
| `InspectWorkflow.For`               | A module's or a chart's, by the level's tool; it carries the import asked                                                |
| `StartInspectCommand`               | Nothing while an inspect of the level runs, nor for an ask the latest was made for; none for a version gone or published |
| `SourceInterface.Finish`            | Only with the rows the `read` step counted                                                                               |
| `RecordSourceInterface`             | Each part moves only steps still open, so a part sent again changes nothing                                              |
| `GroupExecution.ReportStepProgress` | Keeps the step running; the same progress twice changes nothing                                                          |

### Preview a draft version

```mermaid
sequenceDiagram
    participant Author as Environment draft
    participant Ask as PreviewDraftVersion
    participant Preview as DraftVersionPreviewWorkflow
    participant Worker as InstanceStepGroupPlanWorkflow (worker)
    participant Progress as WorkflowProgress (Orchestrator)

    Author->>Ask: the draft
    Ask->>Ask: each built level whose build signature the draft changes
    Ask->>Preview: For(environment, groups) — refused if other work holds a level
    Note over Preview: every group is reached at once
    Preview->>Worker: GroupExecutionReachedDomainEvent { Preview }
    Worker->>Preview: ResolveInstanceConfiguration — records the target and tool context, or fails the step with the reason
    Worker->>Worker: init and plan, or render and diff, on the tool's fleet#59; the output is streamed under each step
    Worker->>Preview: CompleteWorkflowStep(init), RecordPlan(counts) — each seals its transcript
    Worker->>Preview: EvaluateInstancePolicy — records the on-plan verdicts on the step
    Preview-->>Progress: GroupExecutionEndedDomainEvent — the attempt ends
```

| Method / command                                               | Invariant                                                                                                                                                                      |
|----------------------------------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `DraftVersionPreviewWorkflow.For`                              | At least one group, every group a level of its own environment, and every group pinned to the same draft; records the draft's content hash                                     |
| `PreviewStepGroup`                                             | An environment's foundation or slot only; its steps end at on-plan policy; it has no step that changes anything                                                                |
| `PreviewDraftVersion`                                          | A draft only, that builds something; only built levels whose build signature it changes; refused when it changes nothing built, or while another group holds one of its levels |
| `PreviewDraftVersion`, asked again                             | Answered with the draft's preview that is current (same content hash, not stale) and plans or has planned; one that failed, was cancelled or went stale is asked again         |
| A preview's staleness                                          | Stale once a level of its environment was built or torn down after its latest attempt started (`Instance.FirstChangeSince`); says since when and what changed; never current   |
| `CancelDraftVersionPreview`                                    | Cancels every group of the preview that has not ended; nothing where it has ended                                                                                              |
| `ResolveInstanceConfiguration`                                 | If the configuration cannot be worked out, the step fails with the reason; an ended step is left alone                                                                         |
| `CompleteWorkflowStep`                                         | Only for a step type with nothing to report; seals what the step printed                                                                                                       |
| `RecordPlan`                                                   | The same counts twice change nothing; seals what the step printed                                                                                                              |
| `EvaluateInstancePolicy`                                       | At each of the step's checkpoints, from the instance's facts; a preview's verdicts never fail it or hold it                                                                    |
| `IssueExecutionTargetSession` / `IssueStateAccess` with a step | Only for a running instance step group and the targets and state its first step chose; a preview can read and lock, never write                                                |

### Check what stands for drift

```mermaid
sequenceDiagram
    participant Ask as RequestDriftCheck
    participant Check as DriftCheckWorkflow
    participant Worker as InstanceStepGroupPlan (worker)
    participant Instance as WorkloadInstance

    Ask->>Check: For(subject, group) — refused where nothing stands, or if other work holds the placement
    Note over Check: its one group is reached at once
    Check->>Worker: GroupExecutionReachedDomainEvent { DriftCheck }
    Worker->>Check: ResolveInstanceConfiguration — what stands: its target, tool context and applied values
    Worker->>Check: CompleteWorkflowStep(init), RecordDrift(found) — each seals its transcript
    Check->>Instance: RecordDriftCheck(finding) — kept while the deployment it checked stands
```

| Method / command                   | Invariant                                                                                                                                                                                                            |
|------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `DriftCheckWorkflow.For`           | A component's or a resource's subject only; one `DriftCheckStepGroup`; no gate and no policy step                                                                                                                    |
| `DriftCheckStepGroup`              | A component's or a resource's instance only; `resolve`, `init`, `drift`; it has no step that changes anything                                                                                                        |
| `RequestDriftCheck`                | Something stands (`DriftCheckWorkflow.RefusalAt`), a module's or a chart's; refused while another group holds the placement                                                                                          |
| `ResolveInstanceConfiguration`     | For a drift check, the standing deployment's target and tool context, and the values it was applied with where it kept them                                                                                          |
| `RecordDrift`                      | The same report twice changes nothing; 200 drifted and 200 unchanged named, the rest counted; no sensitive value; a chart's objects named by their Kubernetes identity, `Extra` for one the release does not install |
| `IssueStateAccess` (a drift check) | Reads and locks, never writes, as a preview's                                                                                                                                                                        |

### Apply at its instances

```mermaid
sequenceDiagram
    participant Ask as A person or a trigger
    participant Apply as Instance workflow
    participant Group as Instance step group
    participant Worker as InstanceStepGroupPlan / InstanceStepGroupApply (worker)
    actor Person as Approver

    Ask->>Apply: MakeApplyAsync(subject, groups) — each instance refused on its own if busy
    Apply->>Apply: before-deploy policy asked now for every instance#59; a block refuses the request
    Apply->>Group: reached — takes its instance, starts its plan half
    Worker->>Group: resolve, init, plan (fingerprint), then policy — on-plan and before-deploy, of the plan
    Group->>Group: policy passes, passes with the apply skipped (no changes), or waits for people
    Person->>Group: DecideWorkflowStep, every policy at once — a no for any rejects the step
    Group-->>Worker: the policy step passed — starts the apply half
    Worker->>Group: StartApply(fingerprint of the plan made again) — refused and failed if it differs
    Worker->>Group: apply, then RecordOutputs — the instance records the deployment
    Group-->>Group: ended — gives its instance back
```

| Method / command                             | Invariant                                                                                                                                             |
|----------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------|
| `InstanceWorkflowStarter.MakeApplyAsync`     | The workflow's `GatePhase` policy is asked once for all instances; a block refuses everything and records nothing                                     |
| `EvaluateInstancePolicy` (an apply)          | A block fails the step with its verdicts; no changes pass it and skip the change; otherwise it asks for the approvals each policy asks for            |
| `GroupExecution.AskApprovals`                | Passes when nobody is asked, inactive when no policy applies; else waits, saying for which policies and where too few in a scope could agree          |
| `GroupExecution.Approve`                     | For one policy while waiting; only someone its scope admits; never the person who asked for the work, never twice for one policy                      |
| `GroupExecution.Reject`                      | For one policy, by someone who may agree for it; the step ends rejected whatever the others have; the steps after it are cancelled                    |
| `GroupExecution.ReleaseApprovalsOf`          | Only steps still waiting for that policy; it stops asking there, and who agreed stays; a step owing nobody then passes as with its last approval      |
| `StartApply`                                 | Starts the apply or the upgrade when the new plan's fingerprint is the approved one, or, after an interruption, it does only less; fails it otherwise |
| `RecordOutputs`                              | Records the deployment on the instance, made by the group execution, and what is there as healthy                                                     |
| `GroupExecution.RequestCancel`               | Ends a group at rest at once; asks the worker to stop one where a step runs; refused once the group ended                                             |
| `MarkGroupCancelled`                         | Cancels every open step with the cancel's reason; a group that already ended is left alone                                                            |
| The instance lease                           | One holder per instance; a second holder is refused when it is saved                                                                                  |
| `RollBackToDeployment`                       | A component's earlier deployment that was replaced and ran a build; quarantine, slot, instance and policy checked; a release workflow                 |
| `RedeployInstance`                           | The version in force, already released here and still naming the slot; build, freeze, suspension, slot, instance and policy checked                   |
| `RetryWorkflow`                              | Once the latest attempt ended without succeeding; groups that passed are carried; a policy block or a busy instance refuses it                        |
| `RetryWorkflow` adopting                     | Each address one of the latest attempt's failed rows names with an ID, and that earlier work at the instance was making; its group imports it         |
| `RetryWorkflow` replacing                    | As adopting, and the group's plan replaces it too; one address is adopted or replaced, not both; a teardown replaces nothing                          |
| `Adoption.Choose`                            | Adopt where an interrupted try was making it; retry or replace where earlier work's create failed; neither, with why, otherwise                       |
| `ProvisionEnvironmentVersion`                | One provision per published version; the foundation, then each slot after it and the slots it depends on; draining slots are left out                 |
| `PassProvisionQueue`                         | In publish order; waits while an earlier provision runs or other work holds a level; on its turn, unchanged levels inactive                           |
| `GroupExecution.MarkInactive`                | Only before the group is reached; every step inactive with the reason; the groups after it read it as passed                                          |
| `RetryWorkflow` (a version's provision)      | Waits for its turn again; refused once a later version is in force                                                                                    |
| `StartApply`, `ResolveInstanceConfiguration` | Refuse a component's build that is quarantined or gone, failing the step                                                                              |
| `TearDownWorkloadInstance`                   | Not already going; retention permits it; nothing standing reads it; a snapshot it can take; no work holds it                                          |
| `TearDownWorkloadInstance` (grace)           | The retention's grace only where something stands (`GraceBeforeDestroy`): an apply completed and the kept state records resources                     |
| `GroupExecution.PassGrace`                   | Refused before the grace ends; once ended, nothing changes; passing it starts the plan half                                                           |
| `SkipGrace` / `GroupExecution.SkipGrace`     | A placement's teardown only, while its grace is waited out; a reason is required and audited; asked again, nothing changes; starts the plan half      |
| `DecommissionInstance`                       | Only a teardown group's last step; ends the deployment and the placement, and deletes the state the platform kept                                     |
| A teardown cancelled or rejected             | Before its destroy started, the placement is kept, and a retry is refused; a drained slot is schedulable again                                        |
| `DrainSlot`                                  | A drain already waiting only moves its deadline; otherwise the slot is not the environment's last schedulable one and no work holds it                |
| `PassEmpty`                                  | Waits, saying how many stand and the deadline, while placements stand in the slot; passes once none does; a drain ending its slot ends it here        |
| `UncordonSlot`                               | Refused while the slot's drain holds it, waiting or tearing it down: cancelling it before the destroy is the way back                                 |
| `TearDownEnvironment`                        | A reason; no slot or foundation busy with other work; drains every slot from the request                                                              |
| `MarkDrainOverdue`                           | Only for the deadline in force, once it passed, while the slot still drains; marks each placement still standing                                      |

`TearDownWorkloadInstance` asks for a reason, and its refusals are read by one check, `TeardownRequestCheck`, which the
instance's `cannotBeTornDownBecause` reads too, so the instance page offers Tear down only where it would be accepted
and says why not where it would be refused. Decommission policy is judged later, as the teardown is made.

The commands that decide — `DecideWorkflowStep` and `DecideDestination` — carry what one person decided for every
policy they decide, sent together, and each asks `automation:workflows:approve`. A no for any policy rejects the step,
whatever the others have, with the reason it requires, and the agreements sent with it are not recorded; otherwise
each agreement is recorded (`GroupExecution.Decide`). The handler reads where the person stands toward the work's owner
(`ApproverCheck.StandingOfAsync`: `OwningGroup`, `GroupAbove` or `Outside`). The aggregate then asks the policy's
`ApproverScope` whether it admits them ([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)).
The workflow's details say, on each policy's row, why the person reading may not agree for it
(`ApprovalOwedDto.CannotApproveBecause`, from `GroupExecution.ApprovalRefusalFor`): the reasons an agreement sent now
would be refused with.

Suspending or archiving a policy releases what it asked for at every step still waiting for it
(`GroupExecution.ReleaseApprovalsOf`, called by `SuspendPolicy` and `ArchivePolicy`). A suspended policy is not
evaluated for new work, so work already waiting for its approvals would otherwise wait for people nothing asks any
more. The step keeps the policy among those that asked, marked released with why. A step that then owes nobody passes,
and `StepApprovedDomainEvent` carries the reason in `ReleasedBecause`: the apply starts, a release's destination is
looked at again, and the request in the approvers' inboxes settles as "No longer asked". Resuming the policy does not
ask again for work it already let through.

### Settle what nothing runs, and let transcripts go

Two of the Worker's sweeps keep group executions true and small ([ADR012](../../architecture-decisions/adr012-workflows.md),
[ADR013](../../architecture-decisions/adr013-observability.md)):

- **Liveness.** `ListQuietGroupExecutions` lists the group executions of a group the worker runs — a check, an
  inspect, a provision, a release or a teardown — that have a step running and that nothing has written to since a
  time the sweep gives. The sweep asks Temporal about the workflows that may run each, and `SettleQuietGroupExecution`
  settles one that none runs.
- **Transcript retention.** `ListStepTranscriptsPastRetention` lists the steps whose transcripts ended longer ago than
  the retention age, oldest first, and `RemoveStepTranscript` removes one.

| Method / command                      | Invariant                                                                                                                                                                                                                                                            |
|---------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `SettleQuietGroupExecution`           | Refused where the group was written since it was listed; a group that ended is left as it is; a running step keeps what it printed and fails, saying its workflow ended without reporting; a pending step is inactive; a group a person asked to stop ends cancelled |
| `GroupExecution.RemoveStepTranscript` | Only for a step that ended at least the retention age ago and kept a transcript; removed already, nothing changes; its size and line count stay, with its first and last lines and the policy that removed it                                                        |

### Release a component or a resource along its path

```mermaid
sequenceDiagram
    participant Publish as A build released (component), or a spec version published (resource)
    participant Release as ReleaseWorkflow (AlongPath)
    participant Destination as Entry gate
    participant Deploy as Release step group
    participant Exit as Exit gate
    actor Person as Approver

    Publish->>Release: CreateComponentRelease or ReleaseResourceVersion — per environment an entry gate, deploys, departures, an exit gate
    Release->>Destination: reached — PassReleaseDestinations looks, one look at a time per subject
    Destination->>Destination: policy — on-release policy#59; a block fails it, else it passes or waits for the people it asks for
    Person->>Destination: DecideDestination, every policy at once
    Destination->>Destination: destination — waits while held or queued#59; then places each slot and binds its deploy group
    Destination-->>Deploy: reached, the slots depending on nothing first — takes its placement, starts its plan half
    Deploy->>Deploy: policy — on-plan and before-deploy policy of its own plan, and the people they ask for
    Deploy-->>Exit: every deploy and teardown passed — the exit passes as it is reached
    Exit-->>Release: the entry gates of the environments after it are reached
```

| Method / command                        | Invariant                                                                                                                                                                                                                                                                                                                                                                 |
|-----------------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `ReleaseWorkflow.AlongPath`             | At least one destination, each entry gate with its exit gate; only destination, release and teardown groups; no rollback; every deploy group of the release's spec version and, for a component, its build; a name                                                                                                                                                        |
| `ReleaseResourceVersion`                | One release per spec version; none for a version that names nowhere; draining slots are left out; protected placements get no teardown                                                                                                                                                                                                                                    |
| `CreateComponentRelease`                | A deployable build of the component; a published spec version that walks a path; no draining slot named; named by its subject, its build's tag and its revision                                                                                                                                                                                                           |
| `PassReleaseDestinations`               | Each reached entry gate's steps in order. A hold, a dependency not built there, a slot that nothing builds, or the queue makes `destination` wait, with why. A quarantined build or a dependency that binds to no instance fails it. The newest release supersedes an older one waiting. A component's placement moves to the build. An exit gate passes as it is reached |
| `ReleaseWorkflow.Place`                 | Only a deploy group; bound once, and never to a second placement                                                                                                                                                                                                                                                                                                          |
| `DecideDestination`                     | Every policy the person decides, each once. To agree: someone each scope admits, never the person who published the version, and not while a freeze or a suspension holds the destination. A no for any, with a reason, ends `policy` rejected                                                                                                                            |
| `GroupExecution.Supersede`              | Every step not ended ends superseded with the reason; a group already ended is left alone; the attempt ends superseded and is never retried                                                                                                                                                                                                                               |
| `ReleaseWorkflow.MarkReachedProduction` | Once, when a deploy in a production environment first succeeds                                                                                                                                                                                                                                                                                                            |
| `AbandonRelease`                        | A reason; only while the release runs and before it reached production; every group that has not ended is cancelled, and the release records who gave it up and why and is never retried                                                                                                                                                                                  |

| Event                                            | Raised by      | When                                                                                                                                                                                                                                                                                                                                                                   | Audit entry |
|--------------------------------------------------|----------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-------------|
| `WorkflowCreatedDomainEvent`                     | Workflow       | Made                                                                                                                                                                                                                                                                                                                                                                   | Yes         |
| `WorkflowAttemptStartedDomainEvent`              | Workflow       | An attempt opened — starts the worker                                                                                                                                                                                                                                                                                                                                  | Yes         |
| `WorkflowAttemptEndedDomainEvent`                | Workflow       | An attempt ended. For work on an environment, looks at its provisions waiting for their turn, and at the releases waiting for it to be built; for work on a component or resource, at its releases and the destinations waiting for it to be built                                                                                                                     | Yes         |
| `StepExecutionChangedDomainEvent`                | GroupExecution | A step moved. A policy step that passed in a reached instance step group starts its apply half                                                                                                                                                                                                                                                                         | No          |
| `GroupExecutionEndedDomainEvent`                 | GroupExecution | Its last step ended — advances the workflow; for a release's destination, settles what its owners were told it waited for                                                                                                                                                                                                                                              | No          |
| `GroupExecutionReachedDomainEvent`               | GroupExecution | Every group before it passed, or it depends on none and was just made. Starts an instance step group's plan half, or, for a teardown with a grace, the trigger that passes the grace at its end, or, for a drain, a look at its slot, or, for an environment provision's gate, a look at its queue, or, for a release's destination, a look at the resource's releases | No          |
| `ApprovalAskedDomainEvent`                       | GroupExecution | A policy step started to wait for people — tells the people who could give it                                                                                                                                                                                                                                                                                          | Yes         |
| `StepApprovalRecordedDomainEvent`                | GroupExecution | One person agreed for one policy, which it names                                                                                                                                                                                                                                                                                                                       | Yes         |
| `StepApprovedDomainEvent`                        | GroupExecution | Every policy has everyone it asked for, or the last one still asking was suspended or archived (`ReleasedBecause`)                                                                                                                                                                                                                                                     | Yes         |
| `StepRejectedDomainEvent`                        | GroupExecution | A person said no for one policy, which it names                                                                                                                                                                                                                                                                                                                        | Yes         |
| `GroupExecutionCancellationRequestedDomainEvent` | GroupExecution | A person asked it to stop — starts the stop on the worker where a step runs                                                                                                                                                                                                                                                                                            | Yes         |
| `GroupExecutionGraceSkippedDomainEvent`          | GroupExecution | A person skipped a teardown's grace, with the reason the audit log keeps; the step it skipped starts the plan half                                                                                                                                                                                                                                                     | Yes         |
| `GroupExecutionFailedDomainEvent`                | GroupExecution | An instance step group or a release's destination ended because a step failed — tells whoever asked and the nearest approvers                                                                                                                                                                                                                                          | Yes         |
| `DestinationAwaitsDependencyDomainEvent`         | GroupExecution | A release's destination started to wait for something its version reads that nothing builds there — tells the release's owners                                                                                                                                                                                                                                         | Yes         |
| `GroupExecutionSupersededDomainEvent`            | GroupExecution | A newer release took the destination it waited at — settles the approval its people were asked for                                                                                                                                                                                                                                                                     | Yes         |
| `ReleaseReachedProductionDomainEvent`            | Workflow       | A release workflow's first deploy in a production environment succeeded                                                                                                                                                                                                                                                                                                | Yes         |
| `StepTranscriptRemovedDomainEvent`               | GroupExecution | Retention removed a step's transcript, keeping its first and last lines on the step                                                                                                                                                                                                                                                                                    | No          |
| `ReleaseWorkflowAbandonedDomainEvent`            | Workflow       | A person gave up a release along a path, saying why                                                                                                                                                                                                                                                                                                                    | Yes         |

## Webhooks

### Add a webhook

```mermaid
sequenceDiagram
    actor Member as Whoever may change the group
    participant Handler as AddGroupWebhookCommand
    participant Credential
    participant Webhook
    participant Worker as Notifier (Worker)

    Member->>Handler: name, URL, event types, subgroups, narrowing
    Handler->>Handler: reach, the types against the catalog, the URL free in the group, each pick the group's
    Handler->>Credential: new SigningKey credential, owned by the group
    Handler->>Webhook: new Webhook(group, name, url, key, types, subgroups, narrowing)
    Webhook-->>Webhook: raise WebhookAddedDomainEvent, WebhookVerificationRequestedDomainEvent
    Handler-->>Member: the signing key, this once
    Worker->>Worker: send the signed test event
    Worker->>Webhook: ConnectByAnswer, or RecordVerificationFailure
```

The key is `whsec_` and 32 random bytes in base64 — Standard Webhooks' form, which a receiver's library takes as it is
shown — and is returned by the command that made it and never again. Its credential is named in the namespace
`webhooks`, with a random suffix, and says which group's webhook it signs for.

`Update` changes a webhook's name, URL, types, subgroups and narrowing together, raising an event for each that changed;
a new URL waits for its endpoint again. Its narrowing is compared as two sets, so the same picks in another order raise
nothing, and a change to either raises one `WebhookNarrowingChangedDomainEvent` carrying both. `Pause` and `Resume`
raise nothing when it is already so. `RequestVerification` asks for another test, to connect one still waiting or to
see that one connected still answers.

What a webhook is narrowed to is checked by the command, since it asks other aggregates (`WebhookNarrowingCheck`):
every environment in `EnvironmentIds` and every component or resource in `SubjectIds` must exist, be owned by the
webhook's group — or by one of its subgroups, when it covers them — and be reached by the caller. Each refusal names
the environment, component or resource and its owner. Every pick is asked again on each change, so turning subgroups
off while a subgroup's component is picked is refused rather than kept as a pick that could never match. The webhook
itself refuses anything but a component or resource as a subject, and more than 50 of either.

Rotating replaces the key through the credential (`SigningKeyCredential.Rotate`), returning the new key once; the key
before it is kept as its `Retiring` key and signs beside the new one until that key's `Until`, a day later. Removing a
webhook removes its signing key in the same commit; the credential's own commands refuse to register, rotate, move or
remove a signing key ([Infrastructure](../infrastructure/behaviors.md)).

### Publish what happened

`WebhookEventMap.For` says what each domain event publishes — the whole list, pure, asked by the commit of every event
raised, progress included. An instance step group's start, approvals, rejection, success, cancellation and failure
publish the `workflow.group.*` types, and a release destination's approvals and failure do too. A preview's and a drift
check's groups publish nothing. Drift found and put right at a placement publish `instance.drifted` and
`instance.drift-resolved`. A target's, a credential's or a blueprint version's check publishes `check.failed` when its
answer turns failing, and `check.recovered` only when publishing finds the answer before it was a failure.

An answer of `Unknown` publishes nothing. The commit gives every cue an id and a time — its audit entry's, or the
commit's for progress, which writes none — and gathers a subject's, in order, into one `PublishWebhookEventsWorkflow`
trigger partitioned `webhooks:<entity type>:<id>`, handled in the Orchestrator by `PublishWebhookEventsTrigger`.

`PublishWebhookEventsCommand`, sent as the platform, takes each cue in turn:

1. Renders it into its payload record, reading the subject — its names, its owning group, its environment and slot —
   and building its absolute link through the Portal's `/go` page. A subject gone since publishes nothing.
2. Finds the webhooks that want it: the owning group's, and each ancestor's with `IncludeSubgroups`, for which
   `Wants(type, environment, subjects)` holds. A workflow group's environment is its instance's, and its subject its
   workflow's — none for a foundation's or a slot's group; a release's destination is in its environment and about the
   component or resource it releases. An instance's drift is in its environment and about its subject. A check has
   neither, and is never narrowed.
3. For `check.recovered`, reads the trail for the answer recorded before this one, for the same check and scope, and
   publishes only when it was a failure.
4. Writes the envelope once and owes each wanting webhook a `WebhookDelivery` holding it, skipping any already owed the
   event's id.

A workflow group is owned by what it acts on — its component, its resource, or its environment instance for a
foundation's or a slot's group — and its link opens there, on its workflow. A release's link opens on the Activity tab
of what it carries; a check's on the subject, at the version for a blueprint.

### Show who hears of an entity

An environment's, a component's and a resource's pages list the webhooks their events reach
(`ListWebhooksForEntityQuery`): those of the entity's owner, and of each group above it that covers subgroups, for
which `HearsOf(entity)` holds — subscribed to a workflow group type, and narrowed so the entity's events pass. An
environment's own events name no component or resource, so a webhook narrowed to subjects does not hear of it; a
component's or resource's happen in some environment, so a webhook narrowed to environments still hears of it there.
Connection and pausing are left out. Only webhooks of groups the reader reaches are listed, nearest group first, each
with its group and the workflow group types it is sent.

The add and change sheets read whose environments and catalogue they may offer from `ListWebhookCoveredGroupsQuery`:
the group, and every group below it while the webhook covers subgroups.

### Send what is owed

`WebhookDeliveryOwedDomainEvent` becomes a `DeliverWebhookWorkflow` on the notifications queue, partitioned
`webhook:<webhook id>`. The Worker's Notifier reads what to send — the webhook's URL as it is now, and the event's id
and body, or nothing once it is sent or gone. It asks the broker for the key inside the activity that signs and sends,
and records the outcome.

The request is signed per Standard Webhooks — `webhook-id`, `webhook-timestamp` and `webhook-signature`, two signatures
while a rotated key still signs — and posted as `application/cloudevents+json`. A 2xx is sent; 408, 429, a 5xx, a
timeout or no connection is retried for about a day; any other answer fails at once. Outside Development the Worker
refuses an address that is not on the public internet, follows no redirect and uses no proxy
([ADR020](../../architecture-decisions/adr020-webhooks-and-the-event-catalog.md)).

### Connect an endpoint

`WebhookVerificationRequestedDomainEvent` becomes a `VerifyWebhookWorkflow` on the same partition, behind whatever was
owed before it. `GetWebhookVerificationRequestQuery` writes the test event — a new id each time, the same envelope —
for the webhook's URL as it is now; the Worker sends it as it sends a delivery, then records `ConnectWebhookCommand` for a
2xx or `RecordWebhookVerificationFailureCommand` with why, each naming the URL it tested.

### Keep the log thirty days

`ListWebhookDeliveriesQuery` reads a webhook's deliveries owed in the last thirty days, newest first. The Worker's sweep
asks `ListWebhookDeliveriesPastRetentionQuery` for the oldest past the age, at most 200, and removes them with
`RemoveWebhookDeliveriesPastRetentionCommand`, which asks each `IsPastRetention` and writes nothing to the trail.

### Permissions

Each request asks for the permission [Organization — Permission Reference](../organization/permission-reference.md)
lists: a group's webhooks are changed under `organization:groups:write` and read under `organization:groups:read`, both
within reach, and the Worker's requests use the `internal:webhooks:*` and `internal:retention:*` permissions.

### Domain event catalog

| Event                                     | Raised by       | Trigger                                                     | Should start work?                      |
|-------------------------------------------|-----------------|-------------------------------------------------------------|-----------------------------------------|
| `WebhookAddedDomainEvent`                 | Webhook         | constructor                                                 | No                                      |
| `WebhookVerificationRequestedDomainEvent` | Webhook         | constructor, `Update` with a new URL, `RequestVerification` | **Yes** — the Worker sends a test event |
| `WebhookRenamedDomainEvent`               | Webhook         | `Update`, on change                                         | No                                      |
| `WebhookUrlChangedDomainEvent`            | Webhook         | `Update`, on change                                         | No                                      |
| `WebhookEventTypesChangedDomainEvent`     | Webhook         | `Update`, on change                                         | No                                      |
| `WebhookSubgroupsChangedDomainEvent`      | Webhook         | `Update`, on change                                         | No                                      |
| `WebhookNarrowingChangedDomainEvent`      | Webhook         | `Update`, when either set of picks changes                  | No                                      |
| `WebhookPausedDomainEvent`                | Webhook         | `Pause` / `Resume`, on change                               | No                                      |
| `WebhookVerifiedDomainEvent`              | Webhook         | `ConnectByAnswer`                                           | No                                      |
| `WebhookVerificationFailedDomainEvent`    | Webhook         | `RecordVerificationFailure`, when the reason changes        | No                                      |
| `WebhookDeliveredDomainEvent`             | Webhook         | `RecordDelivered` — progress, no audit entry                | No                                      |
| `WebhookRemovedDomainEvent`               | Webhook         | `Remove`                                                    | No                                      |
| `WebhookDeliveryOwedDomainEvent`          | WebhookDelivery | constructor, `Redeliver` — progress, no audit entry         | **Yes** — the Worker sends it           |
| `WebhookDeliveryRecordedDomainEvent`      | WebhookDelivery | `Record` — progress, no audit entry                         | No                                      |

The two that start work are the two that reach an endpoint. The rest are facts worth recording; a delivery's own events
are progress, because the trail already holds the event it carries and the delivery records its own sending.

---

← [Automation — Lifecycle](./lifecycle.md) · [Domain index](../README.md)
