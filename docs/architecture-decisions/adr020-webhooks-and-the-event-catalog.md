---
id: adr-020
title: "ADR020: Webhooks and the Event Catalog"
# prettier-ignore
description: Architecture Decision Record (ADR) for how a group's own systems are told what the platform does — a webhook as a group's integration, the published event catalog and its versioned payloads, the CloudEvents envelope, how an event is owed and sent, how a request is signed and an endpoint connected, which addresses are refused, and the delivery log.
---

## Context

Teams want their own systems told what the platform does: a deployment tracker marking a deploy finished, an incident
tool opening a ticket when a deploy fails, a script waiting for a deploy to start. Notifications (ADR019) tell people
what waits on them; they do not tell a machine, which would have to poll the API to find out.

Five forces shape the answer.

- **A machine reads a contract; a person reads words.** A notification's title is reworded whenever somebody finds a
  clearer one, and a receiver's parser cannot follow it. What a machine is sent has to be named, versioned and
  published, so that a receiver written today still works next year.
- **The domain's events are the model's, not a contract.** They are renamed and reshaped as the model changes
  ([ADR003](./adr003-domain-modeling.md)), carry fields that only mean something inside the Orchestrator, and include
  progress nobody outside needs.
- **Whoever may change a group chooses where its events go.** That is any URL at all, and the Worker that sends it sits
  inside the installation's network, beside the Orchestrator, Identity's internal listener, Temporal and a cloud's
  metadata endpoint.
- **A receiver must be able to tell a request is the platform's**, without a secret it keeps in plain sight, and
  without refusing what arrives while the secret is replaced.
- **Sending must not be able to lose an event or fail a command**, as with notifications: a command that raised an
  event happened whether or not an endpoint answered.

## Decision

### A webhook is a group's integration, kept with the platform's automation

A **`Webhook`** is owned by a group: an endpoint that is sent the events it subscribes to, signed with a key of its own.
It is managed the way the group's notification destinations are (ADR019): changed under `organization:groups:write` by
whoever reaches the group ([ADR006](./adr006-three-layer-authorization.md)), and read under `organization:groups:read`
by whoever reaches it — its members and those of the groups above it. An event about something a subgroup owns reaches
a group's webhook when the webhook covers subgroups, which it does unless told otherwise.

Its reads are narrower than the platform's other reads, which are platform-wide (ADR006). A webhook's URL can carry the
receiver's own token, and its delivery log holds every body it was sent: both are the team's integration with its own
systems, not a catalogue entry for the organisation to browse.

It lives in **Automation**, the module of what the platform does on its own, with its delivery log (`WebhookDelivery`)
and the catalog of what it may be sent, beside the workflows the platform orchestrates. Not in Organization, which
holds who is involved and what they may do: a webhook is a contract with systems the platform does not own — event
types, payload records, schemas, an envelope, a signature — and none of its rules is about people or authority. Within
Automation it has its own folder and namespace, so that contract is never read as part of a workflow's.

**It is not a notification channel.** A notification is addressed by authority to the nearest people who can act,
raised and settled, and worded to be read; a channel only carries it further (ADR019). A webhook is subscribed to by
type and told every event of that type — a plan starting, a deploy finishing, a check recovering, none of which notifies
anybody — and nothing it is sent is settled or edited afterwards. As a channel it would have carried only the
notification topics, in words that change, at the moments somebody had to act. Notifications keep the inbox, email,
Slack and Teams.

### A webhook may be narrowed to environments and subjects

Unnarrowed, a webhook hears every event of its types about what its group owns, and what its subgroups own when it
covers them. It may be narrowed to particular environments (`EnvironmentIds`) and particular subjects — components or
resources, each kept with its type (`SubjectIds`); an empty list means everything. Only what the webhook's group owns
can be picked, with what its subgroups own when the webhook covers them, and only by a caller who reaches it: each pick
must exist, every pick is asked again on each change — so turning subgroups off while a subgroup's component is picked
is refused — and a refusal names what failed. A webhook is never narrowed onto another team's work, where a pick could
never match and its row would say it did.

Narrowing applies to the workflow group and instance types only. On each dimension the webhook narrows, an event
passes only by naming one of its picks: its environment is one of `EnvironmentIds`; any of its subjects is one of `SubjectIds`.
**An event that lacks a dimension the webhook narrows does not pass it.** A foundation's or a slot's group acts on no
component or resource, so it does not reach a webhook narrowed to subjects. Judged on what it does carry instead, a
webhook narrowed to one component would hear of every environment's own work. Checks carry neither dimension and are
never narrowed: a webhook that should not hear of a target, credential or blueprint failing is not sent the check types.

The rule is the webhook's own — `Wants(type, environment, subjects)`, asked by publishing with the environment and
subjects the event's workflow group has — so there is one answer to whether a webhook hears an event.

The narrowing is the webhook's, kept with the group's other settings, rather than a webhook on each environment or
component: a team with one endpoint keeps one webhook, and an unnarrowed one hears of a component the team adds
tomorrow without anybody remembering to. So that whoever changes an environment, a component or a resource can see
who hears of it, each of their pages lists, read-only, the webhooks its events reach (`webhooksFor`, answered by the
webhook's own `HearsOf`), of groups the reader reaches. The list says who hears of the entity, not whether each
webhook is connected or paused this minute.

### The catalog is published, and closed

The types a webhook may subscribe to are a closed list, `WebhookEventTypes`, each named
`dev.lembos.<family>.<event>` — reverse DNS under the platform's domain, as CloudEvents asks of a `type` — and picked
under one of three families:

| Type                                          | Family    | Published from                                                                                |
|-----------------------------------------------|-----------|-----------------------------------------------------------------------------------------------|
| `dev.lembos.workflow.group.awaiting-approval` | Workflows | `ApprovalAsked`: an instance step group's plan, or a release's destination, waits for people  |
| `dev.lembos.workflow.group.approved`          | Workflows | `StepApproved`: every policy the step waited on has everyone it asked for                     |
| `dev.lembos.workflow.group.rejected`          | Workflows | `StepRejected`                                                                                |
| `dev.lembos.workflow.group.started`           | Workflows | `GroupExecutionReached` for an instance step group — progress, which writes no audit entry    |
| `dev.lembos.workflow.group.succeeded`         | Workflows | `GroupExecutionEnded` succeeded, for an instance step group                                   |
| `dev.lembos.workflow.group.failed`            | Workflows | `GroupExecutionFailed`: an instance step group, or a release's destination                    |
| `dev.lembos.workflow.group.cancelled`         | Workflows | `GroupExecutionEnded` cancelled, for an instance step group                                   |
| `dev.lembos.check.failed`                     | Checks    | An execution target's, credential's or blueprint version's check changing to a failing answer |
| `dev.lembos.check.recovered`                  | Checks    | The same check changing to a passing answer, after it had failed                              |
| `dev.lembos.instance.drifted`                 | Instances | `WorkloadInstanceDriftDetected`: a drift check found drift, or other drift than before        |
| `dev.lembos.instance.drift-resolved`          | Instances | `WorkloadInstanceDriftResolved`: a check found nothing, or a deployment put it back           |

Names rather than an enum, because the name is what a receiver switches on: it is never renamed, and a change in what an
event means is a new type. Closed all the same — a webhook subscribes only to what is published, so a name the catalog
does not have is refused as a mistake rather than kept as a type to wait for, and a webhook is sent at least one type.

`WebhookEventMap.For(IDomainEvent)`, beside `WorkflowTriggerMap` and `NotificationMap`, is the whole list of what
publishes. It is pure, and the commit asks it of every event raised, progress included: a group starting writes no audit
entry and is published all the same.

**A check publishes a failure, and a recovery only from a failure.** A check going back to `Unknown` — asked for again
— publishes nothing, as it notifies nobody. A passing answer is published as `check.recovered` only when the answer the
trail recorded before it, for the same check and part, was a failure. Without that, every credential the installation
declares — checked again on every start, through `Unknown` and back to passing — would announce a recovery from
nothing.

**A check's events link to the check that found them**, on its subject's Activity, as its notification opens it; one
no check recorded links to the subject's page.

**Drift is published once for each finding.** The placement raises `WorkloadInstanceDriftDetected` only where a check
finds drift where there was none, or other drift than before (ADR005), so the drift sweep finding the same drift every
few hours publishes nothing again. `instance.drifted` links to the check that found it; `instance.drift-resolved` says
what put it right, `Check` or `Deployment`. Both happen in an environment to a component or a resource, so a narrowed
webhook is narrowed for them as for a workflow group's.

**The test event is in the catalog and nobody subscribes to it.** `dev.lembos.webhook.verification` has a record and a
schema like every other type, so a receiver checks it the way it checks the rest; every webhook is sent it, so it is
not offered for subscription.

### A payload is a versioned record, exported as JSON Schema

Each type's data is a C# record named for its version — `GroupFailedV1` — beside the catalog in the Orchestrator's
Application layer, with a description on the record and on each field a receiver needs explained. A field added that
a receiver may ignore keeps the version; anything else is a new record and a new schema beside the old one, so a
receiver written against v1 keeps working.

A payload carries ids, names as they were when the event happened, the owning group, the environment and slot where
there is one, a reason or message where there is one, and an absolute link into the Portal. A workflow group's events
name the workflow, its attempt and the group, so two groups of one release — two destinations into one environment —
never read as one event sent twice. Every field is present — a null written as null — in camelCase, so every event of a
type has one shape to read.

The records are exported as JSON Schema (draft 2020-12) with `System.Text.Json`'s schema exporter, from the same
serializer options the events are written with, so the schema and the bytes cannot disagree.
`./scripts/export-event-schemas.sh` runs the Orchestrator's host as `event-schemas export`, which writes
`contracts/events/<type>.v1.schema.json` and exits before composing anything else, and removes the file of a type the
catalog no longer has. The files are committed, and `pr-validation` re-exports them beside the GraphQL schema
([ADR009](./adr009-api-surface-and-service-defaults.md)) and fails on a changed file or a new one. Each schema's
`$id` is where it is published, `https://lembos.dev/schemas/events/<type>.v1.json`, which the site serves from a copy
of `contracts/events`.

### The envelope is CloudEvents

A webhook's request body is one CloudEvent 1.0 in structured JSON, `application/cloudevents+json`:

| Attribute         | Value                                                                                          |
|-------------------|------------------------------------------------------------------------------------------------|
| `specversion`     | `1.0`                                                                                          |
| `id`              | The event's id, 32 hex digits: one for every webhook it goes to and every time it is sent      |
| `source`          | The Portal's public origin                                                                     |
| `type`            | Its type in the catalog                                                                        |
| `subject`         | What it is about, as `<entity type>/<id>`: `group-execution/…`, `credential/…`                 |
| `time`            | When it happened, in UTC, RFC 3339 with milliseconds — its audit entry's time, or the commit's |
| `datacontenttype` | `application/json`                                                                             |
| `dataschema`      | `https://lembos.dev/schemas/events/<type>.v1.json`                                             |
| `data`            | The payload                                                                                    |

CloudEvents rather than an envelope of the platform's own, because receivers' tooling already reads it: routing on
`type` and `subject` takes no code written for Lembos.

**Links are absolute, and lead through the Portal's `/go` page**, which turns a place's ids into its address, so the
Orchestrator never spells the Portal's routes. For them, and for `source`, the Orchestrator is told the Portal's public
origin, `Webhooks:PortalUrl`, by its host — the app host from its gateway, the chart from the Portal's public address,
as each tells the Worker for a notification's links. Unset, an event a webhook is owed fails saying so, and its trigger
is retried until it is set; an installation with no webhooks never needs it.

### Published by a trigger per subject; owed with the body that is sent

At commit, every event the map answers for is given an id and a time, and a subject's are gathered, in the order they
were raised, into one `PublishWebhookEventsWorkflow` trigger partitioned `webhooks:<entity type>:<id>`
([ADR007](./adr007-execution-and-synchronization.md)). It is handled in the Orchestrator as `NotifyWorkflow` is
(ADR019): `PublishWebhookEventsTrigger`, an `ILocalTriggerHandler`, sends `PublishWebhookEventsCommand` as the
platform. A trigger rather than work in the command that raised the event, for notifying's reason: what is owed is
written with the event, retried until it lands, ordered per subject, and a command never fails because a webhook could
not be told.

The command renders each event into its record — the subject's names, owner and links read as they are, the facts the
event carries and the subject does not keep (a reason, a count) taken from the event — and finds the webhooks that want
it: the owning group's, and each ancestor's that covers subgroups, that `Wants` it — connected, not paused, subscribed
to the type and, for a workflow group, let through by its narrowing. A workflow group is owned by what it acts on —
a component, a resource or an environment instance — and a checked target, credential or blueprint
by its own. Each of those webhooks is owed a **`WebhookDelivery`**
holding the whole envelope as its body.

**The body is written once, when it is owed.** A retry, and a delivery sent again on request, are the same bytes under
the same id — which is what lets a receiver that took an event once recognise it — and an event says what was true when
it happened, not when an endpoint came back. One id goes to every webhook an event reaches, and a delivery is unique
per event and webhook, so a trigger retried after it committed owes nothing twice.

Owing raises `WebhookDeliveryOwedDomainEvent`, progress like a notification's, which `WorkflowTriggerMap` turns into a
`DeliverWebhookWorkflow` on the notifications queue, partitioned `webhook:<webhook id>`: one webhook's deliveries start
in the order they were owed, and a slow endpoint holds up nobody else's.

### Sent by the Notifier, signed as Standard Webhooks signs

The Worker's Notifier — the account and queue that send notifications (ADR019) — reads what to send
(`webhookDeliveryRequest`: the webhook's URL as it is now, the event's id and body; nothing when it was sent already or
is gone), signs and sends it in one activity, and records what the endpoint answered (`recordWebhookDelivery`). The key
is asked of the Orchestrator's broker inside that activity — `issueWebhookSigningKey` with the webhook's id, audited on
the credential — so it is never an activity's argument or result
([ADR018](./adr018-connection-checks-and-source-access.md)).

**The signature is Standard Webhooks'.** Three headers: `webhook-id`, the event's id; `webhook-timestamp`, when this
attempt was sent, in Unix seconds; and `webhook-signature`, `v1,` and the base64 HMAC-SHA256 of
`{id}.{timestamp}.{body}` under the key. A standard rather than a scheme of the platform's own, because receivers
verify it with the specification's own libraries in every common language, and take the key in the form it is shown.

**Each webhook signs with a key of its own.** It is a credential of type `SigningKey` that the group owns (ADR018),
generated when the webhook is added — `whsec_` and 32 random bytes in base64 — and returned that once, by the command
that added it. Rotating it (`rotateWebhookSigningKey`) returns the new key once, and the key before it goes on signing
beside it for a day (`SigningKeyCredential.Overlap`): every request then carries two signatures, space-separated, as
the specification provides for, so a receiver changes over without refusing anything meanwhile. The key goes when its
webhook does, and cannot be registered, rotated, moved to another owner or removed as a credential on its own.

**What the endpoint answers decides what follows:**

- **Any 2xx** — sent; the webhook records when an event last reached it.
- **408, 429, a 5xx, no answer within 30 seconds, no connection** — what clears on its own, retried on Temporal's
  schedule for about a day. A `Retry-After` is not honoured: the next attempt is the workflow's to time.
- **Anything else** — another 4xx, a redirect — is the same on every attempt, so it fails at once, saying what the
  endpoint answered. A redirect is never followed.

Either way the outcome — the status code, how many attempts, why it failed in words a person can act on — is recorded
on the delivery, never left in a failed workflow.

### An endpoint is connected by answering a signed test event

Nothing is owed to a webhook until its endpoint has accepted a test event. `WebhookVerificationRequestedDomainEvent` —
raised when a webhook is added, when its URL changes and when somebody asks (`sendWebhookTestEvent`) — becomes a
`VerifyWebhookWorkflow` on the webhook's partition, so a test never overtakes what was owed before it. The Orchestrator
writes the test as it writes every event (`webhookVerificationRequest`): type `dev.lembos.webhook.verification`, a new
id each time, the same source, envelope and signature. Any 2xx connects the webhook (`connectWebhook`); anything else is
recorded as why (`recordWebhookVerificationFailure`) and shown on its row.

Both answers name the URL the test was sent to, and an answer about an address the webhook no longer posts to is
dropped: the test of the new one decides. A connected webhook whose test fails stays connected, saying why — one failed
test says less than the deliveries that keep arriving.

So a mistyped address is found while somebody is looking at it, and a receiver that cannot verify a signature is found
before it refuses real events. One group's two webhooks may not post to one URL, which would take every event twice,
signed with different keys.

### The Worker sends only to the public internet

A webhook's URL is HTTPS — or plain HTTP to `localhost` or a name under `.localhost`, for a receiver on a developer's own
machine — and carries no user name or password: the signing key proves who sent a request, and a login in the address
would be a second secret, kept in plain sight on every page that shows it.

Outside Development the Worker refuses to connect to an address that is loopback, private (`10/8`, `172.16/12`,
`192.168/16`, IPv6 unique-local), link-local (`169.254/16`, where clouds serve instance metadata, and `fe80::/10`),
shared (`100.64/10`, CGNAT), multicast, unspecified or reserved. The address is checked as the connection is made, not
as the URL is entered — a name that resolved somewhere public then can resolve inside the cluster now — and the socket
connects to the addresses that were checked rather than resolving the name again; a name with any refused answer is
refused for all of them. No redirect is followed, which would take the request where nothing checked, and no proxy is
used, through which where the event lands would be the proxy's to decide. A refused address fails the delivery or the
test at once, saying which address and why. In Development everything is let through, because the receivers run on
the developer's machine.

The chart lets the Worker reach HTTPS on port 443 anywhere (`networkPolicy.externalHttps`), and other ports only
through `networkPolicy.workerEgress`.

### The delivery log is kept thirty days

A delivery records its status — `Pending`, `Sent` or `Failed` — how many outcomes were recorded, the last status code
and error, when it was owed and when it was sent. Whoever reaches the group reads a webhook's log, newest first, for the
last thirty days (`webhookDeliveries`). **Send again** (`redeliverWebhookDelivery`, `organization:groups:write`) owes it
once more — the same body under the same id — to the webhook's URL as it is now; one still on its way is left to
arrive.

A delivery is kept thirty days from when it was owed (`WebhookDelivery.KeptFor`), and then removed by a Worker
schedule a batch at a time, as audit entries are (ADR003): the age is the Orchestrator's, which refuses a batch any of
which is not yet due, and nothing is written to the trail — the log is the record of what was sent, kept for its age and
no longer. Removing a webhook removes its log.

### Who may do what

A webhook is managed under `organization:groups:write` and read under `organization:groups:read`, both with reach;
the catalog is read with no reach. Publishing, sending, issuing the signing key and sweeping the log are four internal
permissions, held by the platform in-process and by the Notifier; the
[permission reference](../domain/organization/permission-reference.md) lists them. They are internal (ADR006)
because what they record is what an endpoint answered, and a person holding them would be asserting answers nobody
gave. A person who wants to know sends a test event.

### What the Portal shows

A group's page has a **Webhooks** tab ([ADR017](./adr017-portal-page-conventions.md)), shaped as a Versions tab is:
every webhook as a row, with how it stands in a word — waiting, sending or paused — and one open beside the list,
named in the URL. Open, a webhook says why it stands as it does and what its endpoint last answered, then its
deliveries, newest first, each with **Send again**. Adding one shows the signing key once. The key is listed among the
group's credentials, under the namespace `webhooks`; it is rotated from its credential page through its webhook,
which shows the new key once, and removed only with its webhook. An environment's, a component's and a resource's
pages list the webhooks their events reach, read-only.

## Consequences

### Positive

- A team's own systems hear what the platform does as it happens, without polling the API and without anybody's inbox.
- A receiver is written against a published, versioned schema, and every change to one is a reviewed diff.
- A receiver routes on `type` and `subject` with CloudEvents tooling it already has, and verifies requests with the
  Standard Webhooks libraries.
- An event is one id and one body however many webhooks it reaches and however often it is sent, so a receiver
  recognises one it already has by its `webhook-id`.
- A leaked key is one webhook's, and replaced without a moment in which its receiver refuses the platform.
- An endpoint that cannot be reached, or cannot verify, is found when it is added rather than by silence.
- An unnarrowed webhook hears of a component its team adds later with nobody remembering to add it.
- Nothing a group types makes the Worker post into the network it runs in.

### Negative

- What happens while a webhook is paused, or waiting for its endpoint, is not kept for it: resuming sends what happens
  next, never what happened meanwhile.
- A delivery that failed stays failed. After a day of retries only **Send again** sends it, and nothing but its log and
  its row says so — no notification tells the group.
- Delivery is at least once: an endpoint that took a request whose answer was lost is sent it again, so a receiver
  that cannot take an event twice must keep the ids it has seen.
- An event is fixed when it is owed: a name changed since still reads as it was, also when it is sent again.
- Whether a change to a payload breaks receivers is a reviewer's judgement; CI shows the change and does not classify
  it.
- `dataschema` names the site's copy, so a receiver resolving it depends on lembos.dev answering, and on the site's copy
  being refreshed from `contracts/events` when the catalog changes.
- An endpoint whose name resolves to both public and private addresses is refused whole, and one on a port other than
  443 needs the chart's `workerEgress` to allow it.
- Narrowing names ids and needs every dimension it narrows: a component added later is not heard until it is picked,
  a webhook narrowed to components hears nothing of an environment's own work, and a team that wants both keeps a
  second webhook.
- A pick is checked when it is made: an environment or component that moves to another group later stays picked, and
  matches nothing, until the webhook is next changed — when the change is refused, naming it.

### Rejected alternatives

- **Webhooks as a notification channel** — they would have carried only the notification topics, addressed by who must
  act, worded to be read and settled when answered; a machine needs every event of a type, as a contract, whoever acts on it.
- **The domain events as the contract** — every rename and reshaping of the model would have broken a receiver, internal
  fields and progress would have been published with them, and nothing would have said which events were meant to be
  relied on.
- **A permission of its own for webhooks** — pointing a team's events somewhere is a change to the team, as its
  notification destinations are; a permission would have been a change to every role, built-in and custom, for a grant
  nobody needed to narrow.
- **One signing key per group** — a key shown to one receiver would sign for every other, a leak at one endpoint would
  forge them all, and rotating it for one would make every receiver change over at once.
- **Webhooks configured on each environment or component** — a team with one endpoint would need a webhook per
  component, a new component would be silent until somebody remembered to add one, checks have no environment to hang
  one on, and who may manage it would still be the group's question.
- **Sending each event to every webhook in one workflow** — one slow or failing endpoint would hold up the rest, and an
  outcome recorded per event would say nothing about any one endpoint.
- **Any HTTPS endpoint** — the Worker sends from inside the installation's network, and a group could have aimed its
  webhook at the Orchestrator, Identity's internal listener or a cloud's metadata endpoint and read what answered from
  the delivery log.

---

← [ADR019: Notifications](./adr019-notifications.md) · [Index](./README.md) · [ADR021: Documentation from Team Repositories](./adr021-documentation-from-team-repositories.md) →
