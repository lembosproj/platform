---
id: adr-019
title: "ADR019: Notifications"
# prettier-ignore
description: Architecture Decision Record (ADR) for how people learn of what waits on them and what failed — which events notify, who they are addressed to, the inbox that is the main channel, the personal and group channels beside it, how an answer settles what was asked, and how the Portal keeps the count live.
---

## Context

People wait on many things: a plan or a release's destination that needs their approval, work or a destination that
failed, a check that stopped passing, a placement that must leave a draining slot, a release that waits for something
it reads, and drift. Every domain event is already persisted as an audit entry (ADR003), but an audit entry tells
nobody.

Five forces shape the answer.

- **Who is told is a question of authority, not of subscription.** An approval a policy asks for names no person
  (ADR006): whoever is in its scope and holds the approve permission may give it. Telling the wrong people is noise,
  and telling nobody leaves a release waiting.
- **Most of what is asked is answered elsewhere.** Somebody else approves, the work is cancelled, the check recovers.
  A notification left saying "approve this" after it was approved teaches people to stop reading.
- **Delivery must not be able to lose an event or fail a command.** A command that could not tell somebody must
  still have happened; an event that was never delivered must still be.
- **Channels differ in who they reach.** A person's inbox, email and direct message are theirs; a team's mailing list
  or channel is shared, and posting to it once per member would bury it.
- **A chat service is reached from inside the installation.** Lembos usually runs inside a company's network and calls
  out; a channel that needed the chat service to call back would need an endpoint published to the internet, and every
  call on it checked.

## Decision

### The inbox is the main channel

Every notification is addressed to people, and lands first in each one's **inbox**: a `Notification` per person and
per **scope** in the Orchestrator (Organization), shown on the Portal's notifications page and counted on the bell
in its top bar. Personal channels (email, a Slack or Teams direct message) and a group's shared ones (an email
address, a Slack or Teams channel) are additions to it; they reach the same people or the team, and never replace the
record a person reads. A group's own systems are told what the platform does by a webhook, which is an integration with
its own contract rather than a channel ([ADR020](./adr020-webhooks-and-the-event-catalog.md)).

A notification raises no audit entries of its own. The trail already holds the event it reflects, and reading one's
own inbox is nobody else's business — so its only event, `InboxChangedDomainEvent`, is progress (ADR003).

### One map says which events notify

`NotificationMap.For(IDomainEvent)`, beside `WorkflowTriggerMap`, is the whole list. Each event either **raises** a
topic on a scope or **settles** a scope it answers:

| Topic                     | Raised by                                                                                                                  | Settled by                                                                                               |
|---------------------------|----------------------------------------------------------------------------------------------------------------------------|----------------------------------------------------------------------------------------------------------|
| `PlanApprovalNeeded`      | `ApprovalAsked`, an instance step group's policy step starting to wait for people                                          | the group approved, rejected, cancelled or failed; an approval recorded, for its giver                   |
| `ReleaseApprovalNeeded`   | `ApprovalAsked` at a release's destination, as it starts to wait for people                                                | the destination approved, rejected, superseded, cancelled or failed; an approval recorded, for its giver |
| `InstanceWorkFailed`      | `GroupExecutionFailed` at any group but a release's destination                                                            | —                                                                                                        |
| `ReleaseFailed`           | `GroupExecutionFailed` at a release's destination                                                                          | —                                                                                                        |
| `CheckFailed`             | an execution target's, credential's or blueprint version's check failing                                                   | the same check recovering                                                                                |
| `DrainOverdue`            | `WorkloadInstanceDrainOverdue`, a placement still standing when its slot's drain deadline passes                           | the placement leaving the slot                                                                           |
| `ReleaseAwaitsDependency` | `DestinationAwaitsDependency`, a release's destination starting to wait for something it reads that nothing builds there   | the destination ending, however it ends                                                                  |
| `InstanceDrifted`         | `WorkloadInstanceDriftDetected`, a drift check finding drift at a placement, or other drift than the check before it found | a check finding nothing, a deployment over what drifted, or the placement leaving the slot               |

A check going back to `Unknown` — asked for again — does neither. Drift is raised once for each finding: the
placement says it only when a check finds drift where there was none, or other drift than before, so the drift sweep
finding the same drift every few hours tells nobody again (ADR005). It opens the check that found it on its
component's or resource's page. The map is pure: the commit asks it whether an event notifies, and the delivery asks
it again what the event does.

### A scope is the question

A scope is a path naming what was asked: `group-execution/<id>/approval`, `group-execution/<id>/failed`,
`credential/<id>/SourceAccess/Git/verification`. One entry per person per scope, so the same question asked again —
a check failing after it recovered — brings the one entry back unread rather than adding a second, and an answer
settles it for everybody it was put to. Settling says how it ended (`Approved`, `Rejected: …`, `Recovered`) and
counts as read, because nothing is left for its recipient to do. A path, so one answer can settle everything under a
prefix at once.

### Who it is addressed to: the nearest people who can act

The delivery reads the subject and its owning group, then walks up from that group — its members, then each
ancestor's — and stops at the **first level with anybody eligible**. A team answers for its own; a group above is
asked only when nobody nearer can.

- **Approval needed:** those holding `automation:workflows:approve` whom some policy still waiting admits, asked of the
  aggregate (`GroupExecution.CanBeApprovedBy`, for a plan or a release's destination) with where each stands toward
  the owning group — in it, or in a group above it. These are the same checks `Approve` makes, so whoever asked for the
  work, and anybody with nothing left that they may agree to, are never told it waits for them. Where nobody is
  eligible, whoever asked and the nearest holders of `automation:workflows:write` are told that nobody else can
  approve it, so the work does not wait unseen.
- **Work or a destination failed, or a release waits for a dependency:** whoever started it, when that was a person,
  plus those holding `automation:workflows:approve` — the people who answer for the team's changes.
- **Drift, or a drain overdue:** those holding `automation:workflows:write`, who can deploy the placement and so put
  it right.
- **Check failed:** those who may change the subject: `infrastructure:execution-targets:write`,
  `infrastructure:credentials:write` or `infrastructure:blueprints:write`.

`INotificationAudienceResolver` narrows in SQL — active members of each level with what their roles grant — and the
aggregates decide. Only active people are addressed: an invited one cannot act yet.

### Delivered by a trigger, in the Orchestrator, per subject

At commit, every notifying event's audit entry id is gathered per subject and written as one `NotifyWorkflow` trigger,
partitioned `notify:<type>:<id>` (ADR007). Every one goes in one trigger: approving a plan records an approval and
approves the step in one commit — two facts, both of which say something — and one delivery takes both, in the order
they happened, where a trigger each would start two deliveries that run side by side. The partition delivers a
subject's notifications in the order they happened, so a settle never overtakes the raise it answers.

The trigger is handled in the Orchestrator (`NotifyTrigger`, an `ILocalTriggerHandler`), which sends
`DeliverNotificationsCommand` as the platform. It works by audit entry id rather than by event, so it can only ever
deliver what the trail recorded; it is idempotent by the audit entry each notification last reflects, so a retry
changes nothing. `organization:notifications:deliver` guards it; the platform holds it, and so does an Administrator,
who may send it again for entries whose delivery they doubt.

### Beyond the inbox: destinations, owed and sent by the Worker

A **destination** (`NotificationDestination`, Organization) is somewhere notifications go besides the inbox: an owner
— a person or a group — an address, the topics it carries, whether a group's covers what its subgroups own, whether it
is paused, and its connection. The address is a record per type (`DestinationAddress`, ADR003; the types are listed
in [the Organization structural model](../domain/organization/structural-model.md)). Each type checks its own value
as its channel writes it and says which channel it is on and whose it can be, so a rule about a Slack member id or a
Teams channel is a rule the model can state, and nothing is read from the shape of an id. A person's own email has no
address of its own: it is their account's, read when sent. One destination per owner and address is allowed.

- **Channels are offered by the installation's credentials.** `INotificationChannelResolver` says which, each from the
  credential it is sent with: email when the `SmtpRelay` that sends the platform's mail (`uses:mail`) is marked
  `uses:notifications` too, Slack when a `SlackApp` is — one app, for the whole installation, its bot token held as
  any installation credential's secret is (ADR018) — and Teams when a `TeamsBot` is, one bot the same way. A relay
  sending mail alone still sends account mail and codes, and leaves notifications to the chat channels and the inbox.
  A channel not offered shows in no settings and is owed nothing; its destinations wait for it to come back.
- **A person's own channel** is theirs to turn on per topic. Email is connected at once — the address is one
  Identity has proved — and carries what waits on their decision until they choose: the first approval owed to
  somebody who never chose makes their destination, as the platform, with those topics. Slack needs their member id,
  and Teams who they are in Entra, found by an email; anybody could type another's, so each is connected as a group's
  address is: the app messages them a code, and nothing is sent there until they enter it.
- **A chat destination is asked of the chat service before it is added.** A Slack member id or channel id the app
  cannot see — mistyped, a private channel it was never invited to — is refused as it is given, by the Orchestrator
  asking Slack (`users.info`, `conversations.info`), rather than as a code that never arrives. What Slack calls it is
  kept with the id, as the address's `Name`, so a page shows `#platform-alerts` while the id, which survives a rename,
  is what is posted to. A Teams destination is asked of Microsoft the same way (below).
- **A group's destination** is set by whoever may change the group (`organization:groups:write`, with reach) and seen
  by every member. It is posted once for the team, never once per member. An address is connected first: the Worker
  sends a code there, and only the code entered back connects it, so nobody routes a team's notifications to an
  address that does not answer or is not theirs. The code is issued as it is sent — the destination keeps its hash
  and expiry, a day — so the plain code is never in a trigger row or a workflow's history. In Slack and Teams the
  post that carried the code is edited when the code is entered ("Connected") or replaced ("Code replaced"), so a
  channel never goes on showing a code that no longer works.

**Owed in the same delivery.** After the inbox entries are written, `DeliverNotificationsCommand` owes a
`NotificationDelivery` to each destination that wants the topic: each recipient's own, and the owning group's — with
each ancestor's that covers subgroups — once each, whoever the recipients were. A delivery copies what the inbox says
and where it opens, and is unique per audit entry and destination, so a trigger delivered twice owes nothing twice.
Owing it raises `NotificationDeliveryOwedDomainEvent`, progress like the inbox's, which `WorkflowTriggerMap` turns into
a `DeliverNotificationWorkflow` partitioned per destination.

**Sent by the Worker, as the Notifier.** The Worker serves the `notifications` queue as the built-in Notifier account,
whose `internal:notifications:send` reads a delivery, records how sending it went and issues a connection code
(ADR006). A Slack or Teams post asks the Orchestrator's broker for what it posts with inside the activity that posts
(`issueChatCredential`, under `internal:notifications:chat-credential`, audited on the credential), so the token is
never an activity's argument or result. The Orchestrator renders the message: the subject, what it says, the link,
why it reached that address, and its severity — a warning for what waits on a decision, an error for what failed. The
Worker only hands it to the channel, laid out as the channel allows. Its way into the Portal is a link in each — in
Slack never a button, and in Teams an `Action.OpenUrl` — because Lembos takes no calls from either. A delivery read
for somebody no longer active is skipped and recorded so. A send is retried for about a day; an address the relay
refuses, a channel the app is not in or a token no longer accepted fails at once, saying what to do. Either way the
outcome is recorded on the delivery rather than left in a failed workflow.

**A post is edited when its question is answered.** A delivery keeps the scope it tells of and, for Slack and Teams,
where it was posted. When an answer settles the scope's inbox entries, it settles the deliveries too: one already
posted raises `NotificationDeliverySettledDomainEvent`, which `WorkflowTriggerMap` turns into a
`SettleNotificationDeliveryWorkflow` on the destination's partition, behind the post it edits. The Worker edits the
post to say how it ended, keeping its link, in the colour the Orchestrator gives (`settlementSeverity`). One not yet
sent goes out as answered. An answer meant for one person — "You approved" — settles only what went to them alone,
never a group's channel, which would read it as its own. The first answer stands, as it does in the inbox. An email,
once sent, stays as it was.

**Mail is one library, one relay credential and one sender.** `Lembos.Mail` holds how the hop to the relay is
protected (`MailSecurity`) and the look of every message, in the app theme's palettes. The relay is an installation
credential of type `SmtpRelay` (ADR018): where it is, how it is reached, and a login whose password is its secret. The
Worker's Notifier sends all mail, asking the broker for the relay inside each send activity (`issueMailRelay`, under
`internal:notifications:mail-relay`, audited on the credential), so the login is never an activity's argument or
result and is in no configuration but the installation's. The relay's check connects with the protection it asks for
and signs in, sending nothing, so the credential's page says whether mail can leave before any has to. Locally the app
host declares MailPit as that credential, so a developer's platform sends through the same path.

**Identity owes its account mail; the Worker sends it.** An invitation, an address confirmation and a password reset
are written by Identity, where the account is: finished — subject, HTML and text — and stored protected at rest
with a trigger in the same commit (ADR007), so a reset asked for is owed or refused, never lost between the two. The
trigger hands the Notifier only the message's id, because each carries a link that opens the account it names and a
workflow's arguments and results are history anyone reading it sees. The Notifier reads it over Identity's management
listener under `internal:notifications:account-mail`, an internal permission that reads mail and nothing else of an
account. It sends the message in the same activity and has Identity forget it — also when the relay refuses the
address, so a link that will never be sent is not kept — but not when no relay is declared, which a deployment can
still fix. A message older than the day its link stays valid is pruned unsent. Outside Development the chart refuses
a release with no relay credential: a platform that cannot send an invitation or a reset cannot let anybody in.

### Teams is reached through a bot, and only outward

Teams is built as Slack is: one installation credential the platform posts with, a person's own Teams and a group's
channel each connected by a code posted there, and a post edited once its question is answered.

- **The bot is a `TeamsBot` installation credential.** Its identity is the bot's single-tenant app registration in
  Entra and the tenant it is in; its secret is the app's client secret, held as any installation credential's is
  (ADR018). Lembos speaks the Bot Connector's REST protocol and Microsoft Graph over plain HTTPS, with no Bot
  Framework SDK: the SDK is archived, the protocol is unchanged, and the platform calls only four operations, none of
  which needs what the SDK adds for a bot that answers. One `TeamsBot` at most is marked `uses:notifications`.
- **Send only.** The platform calls Microsoft and publishes no messaging endpoint, and the app is notification-only,
  so nothing Teams would send a bot reaches Lembos. What an endpoint would bring comes another way: the ids a
  connection needs are given in the Portal, and an app removed from a team is learnt when a post there is refused.
- **A person connects their own Teams by their email**, their Lembos address unless they give another. The
  Orchestrator asks Graph who it is (under `User.Read.All`, an application permission consented on the bot's app) and
  keeps their Entra object id as the address; the bot then opens a one-to-one conversation and sends the code there.
  An email rather than an object id, because nobody knows their object id; the code proves the address is theirs.
- **A group's channel is connected by its "Get link to channel" link.** The Orchestrator reads the team's channels
  through the Connector (under `Channel.ReadBasic.All` to find the team), which answers only while the bot is in that
  team, so the same call proves the bot can post there and names the channel. A link from another tenant, a team the
  app was never added to, a channel not in it and a private channel, which a bot cannot post in, are refused as the
  link is given, saying which.
- **A post is an Adaptive Card, replaced when settled.** The severity's colour is the card's style, since a card has
  no bar. It is sent alone, never with text beside it, because Teams splits the two and the id kept would be the
  text's. Posts go to the commercial cloud's service.
- **The token is minted per use, and the secret never leaves.** The Notifier is issued a Connector token, which the
  Orchestrator obtains from Entra with the client secret, as it obtains the directory's Graph token (ADR018).
- **The app is the tenant's to install.** The Teams admin uploads the package — the manifest and icons kept in
  `integrations/teams/`, downloaded filled in from the `TeamsBot` credential's page — and installs it with an app setup
  policy; a team's owners add it to their teams. Lembos holds no permission to install anything: a send refused
  because the app is not where it posts fails at once, saying to add it.

### The Portal keeps the count live, as the person

The inbox is read through `notifications`, `unreadNotificationCount` and three marks (`markNotificationsRead`,
`markNotificationUnread`, `markAllNotificationsRead`), every one the caller's own under
`organization:notifications:read`, which every role holds. Another person's id answers as if it did not exist.

A change to an inbox is published after the commit, as entity activity is (ADR013): on the entity-activity
subscription as the `inbox` type's activity, whose id is the person's, on that type's topic alone. One stream carries
every inbox, which the Portal's watcher follows once per pod through the hub every page shares, rather than holding one
stream open per person signed in. Subscriptions are the internal schema's (ADR009), so a person's own client follows
their inbox by reading its count, not by a stream of its own. Hearing it takes `internal:watching:inboxes`, which only
a machine holds — the Watcher role — so a person who subscribes to the type hears nothing: whose inbox changed, and
when, is about a person. Each circuit's `InboxFeed` answers only to its own person's id and re-reads the count as that
person; when the stream comes back after a drop it re-reads anyway. The bell and the page both read from it.

The notifications page is laid out as a detail page is: the list as one tab, and **Settings** as the other, where the
reader turns their own channels on per topic and sees each group's destinations, which those who may change the group
manage.

**Each notice opens where it is acted on.** A place names a page by ids — the Orchestrator never spells the Portal's
routes — and, where there is one, the workflow to open there: an approval, a failure and a release open their
workflow on its subject's Activity; a failed check and drift open the check that found them; a place with a slot and
no workflow opens the slot. A group's email links to `/go`, which turns the place's ids into the page. A link that
leads to a workflow no longer kept says so, and why (ADR005).

**A notification opens on its details first**: what happened, how it stands — answered, and how, or still waiting —
and who it reaches, then the way on to where it is answered. Every list of notifications leads there, the bell's and
the home page's too, so an approval somebody else already gave needs no trip to the work to find that out. Opening it
is reading it.

**The home page leads with the reader's inbox.** What still needs them — unread, or an approval nobody has answered,
which reading does not answer — comes first (`inboxSummary`). What needs attention follows, in what their groups own
only (`ownerIds`). Who is asked to decide is the inbox's answer, so the home page lists no platform-wide queue of
decisions.

## Consequences

### Positive

- People hear of what waits on them without opening the Portal to look, and stop hearing once it is answered: the
  inbox entry and every chat post say how it ended.
- Who is told follows authority as it stands, with no subscriptions to maintain: a new maintainer is told from the
  next event on, and a new approver is emailed from their first approval without turning anything on.
- Nothing is told twice and nothing is lost: the trigger is written with the event and retried until delivered.
- Further channels add to the inbox without changing what is said, to whom, or when: a channel is an address type and
  a transport in the Worker.
- A team hears of its approvals and failures in its own address, once, without every member turning anything on.
- A mistyped or unreachable Slack or Teams address is refused as it is given, not found later by silence.
- Slack and Teams are reached with nothing published to the internet: the platform only calls out, and the
  installation's own administrators decide who has each app.
- Every long-lived secret the channels need lives in one installation credential each, checked and audited when used,
  and rotated without redeploying the Worker.

### Negative

- Recipients are read from the Orchestrator's record of roles, not from tokens: a role granted in Identity alone is
  never asked. The bootstrap administrator is seeded holding Administrator in both for that reason.
- A person in two groups along the walk is addressed at the nearer one only, and a large team at its nearest level
  is addressed whole.
- The inbox only grows until it is read. A failure stays after its group is retried and succeeds, and
  notifications and deliveries are not swept by age.
- A new approver's email destination is written by the platform, so the audit trail shows the platform, not them,
  making it.
- Adding a chat destination waits on the chat service answering and on the app already being in the channel or team.
  A private Teams channel cannot be used at all.
- Teams tells Lembos nothing and is reached in Microsoft's commercial cloud only
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#organization-and-identity)).
- Teams asks more of the tenant. The bot's app needs `User.Read.All` and `Channel.ReadBasic.All`, which read across
  the whole tenant. A person can be reached only after a setup policy installs the app for them, and a team's
  channels only after its owners add it.
- Every message waits on the Orchestrator issuing the relay: with it down, mail — a password reset too — is retried
  until it is back, for up to the day a send is tried.

### Rejected alternatives

- **Subscriptions chosen by each person** — every team would have to opt every member in, and a new member would hear
  nothing until they did. Authority already says who should know.
- **The recipient chosen by the code that raises the event** — every aggregate would need to know about people.
  The map says what happened; the delivery decides who answers for it.
- **Everybody who reaches the subject** — an administrator at the root reaches everything, and would be told of every
  approval in the organisation.
- **Delivering in the command that raised the event** — a command that could not tell somebody would fail, and a
  crash between the commit and the delivery would lose the notification.
- **A notification per event** — the same question asked twice would be two entries, and an answer would have to find
  every one of them.
- **A Slack channel connected by checking the person is a member** — it would need every person's Slack connected
  first and the app to read channel members; the code posted in the channel proves the same thing with no more scopes.
- **Announcing on the entity topics as a read** — every person holds a read, so any of them could follow when anybody
  else is told something; the type is heard under a permission only the watcher holds.
- **A stream per person, opened with their own token** — one held-open request per circuit for as long as each person
  stayed signed in, where every other thing the Portal keeps current shares one per pod.
- **An untyped address** — a string read by owner and channel would hold a Slack channel id and an email address
  alike, and no rule about either could be stated.
- **Posting a group's notification once per member** — a team channel would repeat itself as often as the team is
  large; a group's destination is one post.
- **The relay as the Worker's configuration** — a second place a long-lived secret lived, unchecked and unaudited,
  rotated by redeploying the Worker.
- **Email offered wherever there is a relay** — an installation keeping its notifications to Slack still needs the
  relay for invitations and resets, and would have had email turned on for every approver.
- **Identity sending its own mail** — a second process holding the relay login, and a second set of relay settings to
  keep in step with the first.
- **Account mail in the workflow's argument** — a reset link in Temporal's history is a credential for as long as the
  history is kept, readable by whoever can open it.
- **Teams through a Workflows webhook** — Teams' incoming webhooks are Power Automate workflows: they take a card,
  belong to whoever made the flow rather than to the installation, reach a channel but never a person, and leave a post
  as it was once its question is answered.
- **An inbound endpoint for the bot** — the first endpoint the platform would publish for a chat service to call,
  each call a token to validate against Microsoft's keys. Nothing needs what it buys yet
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#organization-and-identity)).
- **Installing the app through Graph** — the platform would hold a permission to install apps for anybody in the
  tenant, which is the Teams admin's decision to make.
- **Finding a person in team rosters** — only people in a team the app was added to could connect, and every roster
  would be read to find one person.
- **The Bot Framework SDK** — archived, and built for a bot that answers what it is sent.

---

← [ADR018: Connection Checks and Source Access](./adr018-connection-checks-and-source-access.md) · [Index](./README.md) · [ADR020: Webhooks and the Event Catalog](./adr020-webhooks-and-the-event-catalog.md) →
