# Automation — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md), workflows in
[ADR012](../../architecture-decisions/adr012-workflows.md), connection checks in
[ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md), and webhooks and the event catalog
in [ADR020](../../architecture-decisions/adr020-webhooks-and-the-event-catalog.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Automation answers *what the platform does on its own*: the work it orchestrates, and what it tells the systems a team
runs itself. What starts that work is Automation's too — the map from domain events to the work they owe
(`WorkflowTriggerMap`), and the triggers in the Orchestrator that make and advance workflows ([ADR007](../../architecture-decisions/adr007-execution-and-synchronization.md)).

**Workflows.** A workflow is one piece of orchestrated work, of one type, with every step it will run known when it is
made. Its retries are attempts of it, and what each group of steps did in an attempt is kept apart from the definition,
so the workers reporting on groups at once never contend. The connection check and the inspect, which reads a draft
level's source and imports it where asked, are workflows. So is all work at instances: a provision, a release, a
teardown, a drain, a preview and a drift check. There is no other record of work at an instance.

**Webhooks.** A group's webhooks, what each was sent, and the catalog of event types the platform publishes to them.
Every other part of the platform describes it to itself; this is a contract with systems it does not own. Its event
types are never renamed, its payloads are versioned and exported as JSON Schema, and a request is signed so its
receiver can tell it is the platform's. What an event says is rendered from the other modules — a group execution, a
release, a checked credential, drift at an instance — and nothing there knows a webhook exists.

A notification is not automation. It tells people what waits on them, addressed by authority, and lives in
[Organization](../organization/README.md); a webhook tells a machine every event of the types it subscribes to.

---

## Ubiquitous language

### Workflows

| Term                    | Meaning                                                                                                                                                                                                                                                                                                      |
|-------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Workflow**            | One piece of orchestrated work of one `WorkflowType`, about one subject, every step group and step fixed when it is made.                                                                                                                                                                                    |
| **Attempt**             | One execution of a workflow over its steps. A retry is the next attempt; nothing else is.                                                                                                                                                                                                                    |
| **Step group**          | Steps that move together, one class per type: a gate, one thing a check asks of its subject (the target, the credential's issuer, one type of source it opens), an inspect's one reading, or an instance step group.                                                                                         |
| **Inspect**             | A workflow that reads a draft level's source onto its source interface and imports it where asked: an `InspectModuleWorkflow` for a Terraform module, an `InspectChartWorkflow` for a chart.                                                                                                                 |
| **Provision workflow**  | A workflow that builds an environment's levels: a published version's build, or a torn-down slot brought back. It belongs to the environment.                                                                                                                                                                |
| **Preview**             | A `DraftVersionPreviewWorkflow`: a plan of each built level whose build a draft environment version changes, against the real state, which changes nothing.                                                                                                                                                  |
| **Instance step group** | A step group that works on one instance — a component's or resource's in a slot, an environment's foundation, or a slot — and holds it while it runs. Its first step works out the configuration; the tool's steps follow. A preview step group only plans; a release step group names the build it deploys. |
| **Step**                | One predefined action, of a `WorkflowStepType` whose report has a shape of its own.                                                                                                                                                                                                                          |
| **Group execution**     | What one group did in one attempt: an execution per step. An aggregate of its own, the one the worker writes.                                                                                                                                                                                                |
| **Step execution**      | What a step did in one attempt: its status, times, the report it ended with, and why it failed or did nothing.                                                                                                                                                                                               |
| **Report**              | What a finished step found, in its step type's shape — for a check, the answer it recorded on its subject.                                                                                                                                                                                                   |
| **Inactive**            | A step nothing applied to when it was reached, marked with why and never removed, so what would have run stays readable.                                                                                                                                                                                     |
| **Interruption**        | A worker going away mid-step: the step returns to pending and is tried again inside the same attempt.                                                                                                                                                                                                        |

### Webhooks

| Term                | Meaning                                                                                                                                                                                              |
|---------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Webhook**         | A group's endpoint, sent the event types it subscribes to, each request signed with a key of its own. Owned by the group, changed by whoever may change the group, read by whoever reaches it.       |
| **Event catalog**   | The closed list of types the platform publishes (`WebhookEventTypes`), and for each the record its data is (`WebhookEventCatalog`).                                                                  |
| **Event type**      | One entry in the catalog, named `dev.lembos.<family>.<event>` — `dev.lembos.workflow.group.failed`. Never renamed: a change in meaning is a new type.                                                |
| **Family**          | Which part of the platform a type tells of — `Workflows`, `Checks` or `Instances` — and what types are picked under.                                                                                 |
| **Payload**         | The data an event carries, a record named for its version (`GroupFailedV1`), exported as JSON Schema to `contracts/events/`.                                                                         |
| **Envelope**        | The CloudEvent 1.0 an event is sent as: its id, source, type, subject, time and schema around the payload.                                                                                           |
| **Signing key**     | The `SigningKey` credential a webhook signs with ([Infrastructure](../infrastructure/README.md)), generated by the platform and shown once. After a rotation the key before it signs for a day.      |
| **Test event**      | `dev.lembos.webhook.verification`, sent to connect a webhook and whenever one is asked for. In the catalog, never subscribed to.                                                                     |
| **Connection**      | Whether a webhook may be sent its events: `Pending` until its endpoint accepts a test event, then `Connected`.                                                                                       |
| **Narrowing**       | The environments (`EnvironmentIds`) and the components or resources (`SubjectIds`) a webhook's workflow group and instance events are limited to. Empty means everything; checks are never narrowed. |
| **WebhookDelivery** | One event owed to one webhook, holding the exact body sent, and how sending it went. The delivery log is a webhook's deliveries of the last thirty days.                                             |
| **Cue**             | What one domain event publishes: a type, its subject, and the facts the event carries that the subject does not keep (`WebhookCue`, from `WebhookEventMap`).                                         |

---

← [Organization — Permission Reference](../organization/permission-reference.md) · [Domain index](../README.md) · [Automation — Structural Model](./structural-model.md) →
