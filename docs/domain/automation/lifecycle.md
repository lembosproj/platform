# Automation — Lifecycle

## Workflows

### An attempt

```mermaid
stateDiagram-v2
    [*] --> Running: made, or retried
    Running --> Succeeded: its last group ended, none failed
    Running --> Failed: its last group ended, a step failed
    Running --> Rejected: its last group ended, a person said no
    Running --> Cancelled: its last group ended, a person stopped one
    Running --> Superseded: its last group ended, a newer release took a destination
    Failed --> [*]: retried as the next attempt
    Rejected --> [*]: retried as the next attempt
    Cancelled --> [*]: retried as the next attempt
    Superseded --> [*]
    Succeeded --> [*]
```

A workflow opens its first attempt when it is made, with a group execution per group: the groups with none before them
reached at once, the rest as the groups before them pass. `Retry` opens the next over the same steps once the latest ended
without succeeding; it is refused while an attempt runs, after one succeeded, after one was superseded, and for a
release somebody abandoned. For work at instances, a group that
passed is carried into the next attempt (`GroupExecution.CarriedOver`): reached and ended at once, its steps skipped with
"Succeeded in attempt N", raising nothing and holding no instance. A retry a policy now blocks is refused — a published version's provision waits for its
turn again instead — and every other group runs again from its first step. An attempt's ending is decided in the
Orchestrator once its last group has ended, one decision at a time per workflow, and a second ending changes nothing:
failed where any step failed, rejected where a person said no at a policy step, superseded where a newer release took a
destination it waited at, cancelled where a person stopped a group, and succeeded otherwise.

### A step

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> Waiting: reached, and held by something outside it
    Waiting --> Running: let go
    Pending --> Running: started, once what it follows passed
    Running --> Pending: interrupted
    Running --> Succeeded: completed with its report
    Running --> Failed: could not do its work
    Pending --> Skipped: not needed this time
    Pending --> Inactive: nothing applied to it
    Pending --> Cancelled: a group before it cannot pass, a step before it was rejected, or a person stopped the group
    Waiting --> Cancelled
    Running --> Cancelled: a person stopped the group, and the tool stopped
    Waiting --> Succeeded: every policy has everyone it asked for
    Waiting --> Rejected: a person said no for a policy that asked for approval
    Waiting --> Superseded: a newer release took the destination
    Pending --> Superseded
    Pending --> Succeeded
    Pending --> Failed
```

Every move is idempotent by state: a report that would put a step where it already is changes nothing and raises
nothing, because the activities reporting run at least once. A step that has ended cannot be started again; an
interrupted one is pending again and counted on its group execution, and keeps when its next try is due until it
starts again. A step's work waits for its group to be reached and for the steps it names to have passed; a group is
reached, or its steps cancelled, by the attempt's advance.

A step left running by a workflow that went away is ended by the liveness sweep: it fails, saying its workflow ended
without reporting, and the steps after it are inactive — or, where a person asked the group to stop, they are all
cancelled. Retry takes a failed group up again.

### An instance step group

An instance step group holds its instance from when it is reached until it ends (ADR012). A person stops it with a cancel: where no
step runs, such as while its policy step waits for approvals, every open step is cancelled at once; while a step runs, the Orchestrator
asks the worker to stop the tool, and the worker ends the step with what it printed and cancels the rest. A cancel
asked again while the stop is on its way changes nothing; a cancel of a group that ended is refused.

### A connection check

Made in the Orchestrator from a subject's ask, one at a time per subject. While a check of the subject runs, the ask
waits, and the check's end makes the next one from it. An ask the latest check was already made for is not checked
twice: the attempt's end closes it on the subject, answered or not, in the same save. So a check that could not run is
retried by a person rather than made again by itself, and the subject never reads "checking" for an answer that is not
coming.

### An inspect

Made in the Orchestrator from a draft level's ask — a check that found its artifact, or an import — one at a time per
level, by the rule checks follow. None is made for a version gone or published, or a level that names no source; its
ask is closed instead. While it runs its `record` step reports how many batches are stored; the last one finishes the
reading on the subject and applies the import, and the attempt's end closes the asks it was made for.

## Webhooks

### Webhook

```mermaid
stateDiagram-v2
    [*] --> Pending: added (a test event owed)
    Pending --> Pending: RecordVerificationFailure / RequestVerification
    Pending --> Connected: ConnectByAnswer (the URL tested is its URL)
    Connected --> Connected: RecordVerificationFailure / RequestVerification
    Connected --> Pending: Update with a new URL (a test event owed)
    Pending --> [*]: Remove
    Connected --> [*]: Remove
```

Added waiting for its endpoint: the constructor raises `WebhookVerificationRequestedDomainEvent`, and nothing else is
owed to it until the test event it starts is accepted. A changed URL goes back to waiting, with the old answer cleared,
and asks for a test of the new one; changing its name, its types, whether it covers subgroups or what it is narrowed
to keeps the connection, because the endpoint has not moved.

A failed test keeps the state it finds: one waiting goes on waiting, one connected stays connected, and either says why
in `ConnectionMessage` until a test is accepted. An answer about a URL it no longer posts to is dropped. The same
answer twice changes nothing, so a test recorded again by a retried activity raises nothing.

Pausing is beside the connection rather than a state of it: `Pause` and `Resume` keep `Connection`, and only a
connected webhook that is not paused is owed anything. Nothing owed while it was paused or waiting is kept for later.

`Remove` records its going; the command deletes the row — its deliveries with it — and its signing key in the same
commit. There is no archived state: a removed webhook posts nothing and has nothing left to read.

### WebhookDelivery

```mermaid
stateDiagram-v2
    [*] --> Pending: owed
    Pending --> Sent: Record(Sent)
    Pending --> Failed: Record(Failed)
    Failed --> Sent: Record(Sent)
    Sent --> Pending: Redeliver
    Failed --> Pending: Redeliver
    Pending --> [*]: past thirty days, swept
    Sent --> [*]: past thirty days, swept
    Failed --> [*]: past thirty days, swept
```

Owed by publishing, with its body; owing raises `WebhookDeliveryOwedDomainEvent`, which starts its sending. `Sent` is
final for a send: an outcome reported again, by an activity delivered twice, changes nothing. `Redeliver` owes it again
— the same body under the same id — and raises the owed event again; one still `Pending` is left to arrive.

A delivery is kept for `WebhookDelivery.KeptFor`, thirty days from `CreatedAt`, whatever its status, and then removed
in batches by the Worker's sweep. `IsPastRetention` is what the removal asks, so a batch holding one not yet due is
refused whole. The log never shows one older than thirty days, swept or not.

---

← [Automation — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Automation — Behaviors](./behaviors.md) →
