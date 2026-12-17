---
id: adr-013
title: "ADR013: Observability"
# prettier-ignore
description: Architecture Decision Record (ADR) for how what changes is watched — a transcript stream that is also kept, chunk by chunk, in a store behind the Orchestrator and read by range, an entity-activity announcement on every commit, subscriptions keyed on what a page has open, and one upstream stream per key per Portal pod opened as the Portal's own watcher.
---

## Context

[ADR007](./adr007-execution-and-synchronization.md) settles how work is carried and says one sentence
about watching it: *the Orchestrator can expose a workflow's status through its own API so the Portal
can show progress*. [ADR017](./adr017-portal-page-conventions.md) settles what a Portal page is, and its
premise is that a screen cannot misrepresent what the server said. A page that shows what it read until
somebody presses refresh does exactly that, for as long as it stays open.

Two things are watched, and they differ in nature.

**A step's transcript is large, written once and read rarely.** Every step that runs a tool
([ADR012](./adr012-workflows.md)) produces a transcript that a person is expected to read — and, where approval is
required, **agree to** before anything is applied. A terraform plan is thousands of lines; an apply writes megabytes
per slot. Somebody reads it while it runs, somebody may read it later, and somebody who opens the page halfway
through an apply wants what they missed. A text column on the step holds it badly: every read of a step
becomes a read of its transcript, nothing bounds it, and nothing exists until the phase ends.

**Everything else is small and read often.** A page is open on an environment, a component, a group, a
list of blueprints. What it shows changes under it — a group finishes, a release settles, a slot reports
drift, a colleague renames the system — and the page has no way to know. An announcement that names the aggregates
to watch by hand is the right shape and the wrong scope: a new type of thing to watch means remembering to extend a
map, and the pages that watch are the ones somebody extended it for.

**A subscription as the person does not scale to every page.** The Portal acts as the signed-in person
on every call ([ADR006](./adr006-three-layer-authorization.md)), and the generated client's subscription
transport is a WebSocket pooled by address — one socket shared by every circuit on a server, carrying
whichever person's token opened it — so it cannot carry one person's subscription. Subscribing as each person instead
holds one request open per circuit per thing on screen: forty people with one environment open are forty held-open
requests for one topic.

## Decision

### Two streams: the transcript, and what changed

Both are subscriptions on the internal schema (ADR009), which the Portal holds as its watcher — one stream per
group execution or key per pod, for every page showing it — and no person's client holds itself. `onExecutionLog`
carries tool output as it is produced. `onEntityActivity` carries the fact that an
aggregate changed. A page watching a group execution subscribes to both, and neither is inferred from the other: a
page that watched only the transcript would learn an apply had finished only because the stream stopped, and
everything else on screen would stay stale.

### Transcript chunks are transport and record

The Worker sends a phase's output in chunks through `appendExecutionLog`. Each chunk is numbered by its **attempt** and
its **sequence** within the step. The attempt is the group execution's interruptions plus one. Temporal's own count
starts again at one each time it delivers the activity again, so a resumed step's chunks would get the same numbers as
the first try's.

The Orchestrator publishes each chunk to the topic of the group execution. While the step is running, it also appends
the chunk to the step's transcript in `ITranscriptStore`, stored under the step execution's id. So the chunks are the
transcript; there is no second copy written at the end. A chunk is joined to its step by id, not to its phase by name,
and the attempt and sequence order it within the step. A chunk sent twice lands on the name it already has and is kept
once. Several phases sharing a step — an approved apply re-plans in the step it then applies in — carry one numbering
between them, and the relay is flushed before the step is closed, because closing it is what seals the transcript.

### The store is behind the Orchestrator, and is not the database

The Orchestrator is the only writer ([ADR002](./adr002-system-design.md)): the Worker already sends every
chunk through it, so keeping them needs a destination rather than a new path, and a Worker writing the store
itself would be a second writer of what a step did and would hold a storage credential on every pod.

The store keeps **encrypted files**, in one of three places that follow the chart's dependency modes:

- **`Disk`** (`simple`, the default) — a directory, `Transcripts:Directory`, set like the Worker's tool
  workspace: `.lembos/transcripts` under `aspire start`, a mounted volume in the chart. Several replicas need a
  volume they share; the chart refuses a high-available install on one that cannot be.
- **`S3`** (`external`) — an S3-compatible bucket: S3, MinIO, Ceph, Google Cloud Storage's interoperability
  endpoint. Reached by a role assumed through STS (`RoleArn`, with an `ExternalId` where the trust policy asks for
  one), by keys from the setup spec, or by the pod's own workload identity — a role from the keys where both are
  given, from the pod's identity otherwise, and renewed before it expires.
- **`AzureBlob`** (`external` on Azure) — a container in an Azure storage account. Reached as the pod's managed
  identity, through AKS workload identity where the pod has it, or by the account's key where the account accepts
  keys. Its own store rather than a volume mounted from Blob Storage: a mounted container renames a file by copying
  it, and each pod caches what the container holds, so one replica would see another's chunks late.

**The bucket or the container is deployment configuration, not an execution target.** A target is an account the
platform deploys into, managed in the Portal by whoever owns it, and archived, rotated and re-pointed as teams
change; the bucket is the platform's own, like its database. Taking the bucket's identity from a target would let
archiving that target stop the platform keeping transcripts, and let whoever may edit it point every team's
transcripts — which carry whatever tools printed — at an account of their choosing. It would also need a target
before a fresh install could keep anything. What the bucket and the targets share is how AWS is reached: the three
ways in, and one piece of code (`Infrastructure/Aws`) that the session broker
([ADR011](./adr011-execution-targets.md)) and the bucket both build their clients from.

Not the database: a transcript is megabytes written once and read rarely, and rows would put it beside the
state every request touches. The layout is the same in every place. While a step runs its folder holds a file
per chunk whose **name is its index** — attempt, sequence, length and line count — so a range is found by
listing, without decrypting anything before it. When the step ends the chunks become **segments of a fixed
size**, each encrypted on its own, and a `sealed` file with the totals; the chunks go. A seal retried after its
command failed finds the `sealed` file rather than writing again, and a bucket that refuses the seal leaves the
step closed with its chunks as they arrived — a step that could not be closed would leave a finished group
looking as if it were still going. A step that runs again after it ended discards its transcript and starts a
new one; an interrupted attempt's chunks stay, ahead of the next attempt's.

Encrypted with the Orchestrator's Data Protection key ring, under a purpose of its own, the way the credential
protectors do: a transcript carries whatever a tool printed, so read access on the volume, the bucket or the container
must not be read access on that.

**An entity's documentation snapshot lives in the same store**
([ADR021](./adr021-documentation-from-team-repositories.md)), under `documentation/`, one folder per read: a team's
Markdown and images, kept encrypted, out of the database it would otherwise grow with every read. A read's start
removes what earlier reads left beside the snapshot shown, and removing the source removes the rest; retention never
reaches it.

**The state Lembos keeps lives in the same store** ([ADR012](./adr012-workflows.md)), under `states/`, for the same
reasons: state holds every attribute of every resource, sensitive ones included. Retention never reaches it: a state
goes with its subject.

### The step holds a reference and totals, not text

A workflow's `StepExecution` holds the transcript's reference, its length in bytes, its line count and its SHA-256
digest (`TranscriptSeal`). The reference names the store as well as the place, so a transcript can be read while that
store is configured. The read model shows the totals (`StepTranscript`). The text is read by range, using the step's
id.

### Read by range, through the Orchestrator

`stepTranscript(stepId, offset, length)` returns a slice and the totals: from an offset, or — with none — the
last `length` bytes, opened on a whole line, which is where a failure explains itself. A slice never cuts a
character. **Never a signed URL**: a link to the object would be a second gate, valid for whoever holds it for as
long as it lasts; read here, `automation:workflows:read` stays the only one.

A late subscriber reads **the head from the store and the tail from the stream**, in that order around the
subscription: the Portal opens the stream, then reads the store; the read of a running step names the last
chunk it covers, and a live chunk at or before it is dropped. Nothing falls between the two and nothing prints
twice, and no catch-up buffer beside the store is needed.

### Retention removes the object and keeps the excerpt

`platform:transcripts:retention` (ninety days by default; zero keeps every transcript) is the age, measured from
when a step ended. The **Orchestrator owns the age**: it lists the step executions past it
(`stepTranscriptsPastRetention`) and refuses to remove one that is not, so the account allowed to remove them cannot
shorten the policy by asking. The **Worker owns the cadence**: a Temporal schedule, registered only where there is an
age, asks hourly for the steps past it and has the Orchestrator remove each (`removeStepTranscript`). Removing keeps the
transcript's first and last lines on the step, records when and under which policy (`Kept for 90 days`) the rest went,
keeps the totals and the digest, and deletes the files. The Portal shows the kept lines in place of the transcript.

### The domain events are the registration

An aggregate that raised a domain event in a commit is announced, once, carrying its id, its type, what
happened to it — created, changed, archived, restored, deleted — and the version it is now at. The
collection point is the unit of work's save, where the audit entries and the workflow triggers are
already decided from the same events; the announcement is one more thing an event obliges. Announcing is
done by the behaviour that commits, after the commit, because a page told to re-read a change that has
not landed sees the old state.

The consequence worth stating: **every aggregate announces, because every aggregate raises.** A guard
test reads the IL of every public mutator of every aggregate root and fails on one that writes state and
raises nothing — the change nobody would be told about. The map names only what is particular to one
aggregate: its parents.

### Announced on itself, its parents, and — for arrivals and departures — its type

A change is published on the entity's own topic and on the topic of every parent whose page draws it: a
group execution's workflow and subject; a workflow's subject; a component's system and owner. A
page follows its own id and hears about everything beneath it without naming any of it.

A change that makes an entity join or leave the active population of its type — created, archived,
restored, deleted — is published on the type's topic as well. A change to a row that is already there is
not: a list follows the rows it shows by id and hears about those, and what it cannot know in advance is
a row it does not show yet. Otherwise every list of workflows would hear every step of every workflow.

### Announcements are thin, and carry the version

An announcement says what moved and to which version. The page re-reads whatever it shows, which keeps
**one authority for what an entity is** and means a read model can change without an event shape having
to follow it. The version is the concurrency token after the commit: a page already showing it does not
re-read, which removes the re-read a page would otherwise make for its own save and makes a duplicate
delivery free.

### Delivery is a lookup

One field carries every aggregate, so no single permission gates it. Each announcement is withheld
unless the subscriber may read the type it names, decided from a table in `Lembos.Core` that maps every
entity type to its read permission, computed once when the subscription opens and consulted per event.
The Orchestrator holds the table against the Domain's catalogue of types with a test; the Portal reads
the same table from the other side.

### One stream per key per Portal pod, as the Portal's own watcher

A page registers what it shows with a registry the pod keeps: its entity id from the route before the
first read, the parents it draws after it, and for a list its type and the ids of its visible rows. The
registry counts listeners per key, opens one upstream stream when the first page registers a key and
closes it when the last leaves, so a pod only ever receives announcements for keys somebody on it is
showing.

The stream is opened as the Portal Watcher — a declared service account holding the Watcher role: every read a person
may hold, and every inbox's announcement (ADR019), which only a machine may hear. Its subscriptions, and one read, are
where the Portal stops acting as the person:

- **Activity is safe** because an announcement is an opaque id, a type and a version, and every read it provokes is
  made as the person.
- **The one read as the watcher** is a person's access, when that person or a role they hold is announced: somebody
  whose roles were all taken away can no longer read their own. It decides only when their token is renewed (ADR006),
  and shows them nothing.
- **A step's transcript is safe** because the page showing it read the group execution as its person first, and the
  permission that reads one reads every one (`automation:workflows:read`, ADR006).
- **What a person's page may register** is decided from the circuit's own permission claims before anything is
  delivered: a page registering a type it may not read is refused at registration.

A stream that drops is reopened after a delay that doubles to a ceiling, and once the server has accepted it again every
page on the key re-reads once, for whatever happened in between. A group execution's transcript stream is reopened the
same way — the Orchestrator ends every subscription when it stops, and expects its clients back — and each page on the
group execution reads its running steps from the store again.

### Every page follows, and a sheet says when it moved

Following is in the component base, not opted into: a detail page follows its route id and re-reads
quietly on a settled burst; a list page follows its rows and its type and re-reads its page of results
quietly; a page that shows more than its entity re-reads that too. A sheet opened on an entity is never
reloaded over the person typing — its values were captured when it opened — and it follows the entity it
edits for as long as it is open, so an announcement of a newer version becomes a line above the form. The
save still goes, carrying the version noted when the sheet opened — not the page's, which keeps re-reading
underneath it — and the server refuses it with `PRECONDITION_FAILED` once that is no longer current
([ADR008](./adr008-orchestrator-application-layer.md)): the sheet stays open and says to re-read. The version is sent
only on a command for the entity the sheet was opened on, and only on its first save, since the sheet is not told the
version that save produced. A sheet about another aggregate than the page's — an instance spec, on its component's or
resource's page — sends that aggregate's own version.

### Ids are untyped

Both subscriptions take one `UUID`, or for a population one type name, and no accompanying type beside an
id. The subscriber named the id, so it already knows what it is, and ids are version-7 GUIDs unique
across every aggregate. A type argument beside an id would be a second way to get the same answer wrong.

## Consequences

### Positive

- A reviewer sees a plan while it is still a plan, which is what makes an approval gate meaningful
  rather than ceremonial — and a reviewer who opens it halfway sees all of it.
- A transcript of any size is kept whole and read in bounded pieces; no row carries it, and retention bounds
  how long it is kept.
- No page shows what it read until somebody presses refresh, and no page opts into that: a new page
  keeps up because its base does, and a new aggregate is announced because it raises.
- The database is neither the transport nor the store for a payload read rarely, and announcements are not
  the transport for state: tool output volume does not become database write volume, and a read-model change needs no
  event-shape change to follow it.
- The connection count is bounded by the keys a pod shows, not by the circuits on it.
- A reader hears only about what they may read, and the decision costs a set lookup.
- An operator can give read access to the volume, the bucket or the container without giving access to what tools
  printed: every transcript is encrypted with the Orchestrator's key ring.
- A Portal that cannot keep up says so: without its watcher key it refuses to start, rather than showing stale pages.

### Negative

- **The disk store needs a shared volume to scale out.** A chunk reaches whichever Orchestrator replica
  answered, so replicas with a disk each would hold part of a transcript. More than one replica means a
  volume every replica mounts, or a bucket.
- **Changing store leaves earlier transcripts behind.** A reference names its store; a transcript sealed on
  disk is not readable once the Orchestrator keeps transcripts in a bucket, until it is moved or expires. Kept state
  is refused the same way, and never expires, so a move of store has to carry it.
- **A chunk the relay could not deliver is not in the transcript.** The relay is best effort, so an
  Orchestrator unreachable for a moment leaves a gap. What the executor sends when it closes the step is kept
  only where nothing streamed at all.
- **Retention is only as prompt as the sweep.** A transcript past its age stays until a sweep reaches it.
- **The re-read fan-out is unchanged.** Forty people with one environment open are forty queries per
  settle window, made as forty persons because the answers can differ per person. What this decision
  bounds is the connection count and the Orchestrator's per-subscriber filtering; the reads are the
  Portal's architecture ([ADR017](./adr017-portal-page-conventions.md)), and Blazor Server's.
- **The Portal holds one credential of its own.** The watcher's private key is one more thing the setup
  tool mints and the chart carries.
- **The guard reads IL, not behaviour.** A mutator that only appends to a collection is not seen writing,
  and one that raises on a path it never takes is seen raising. It catches the common omission, not
  every one.
- **Instance specs are announced under the component's read**, because one permission per type is what makes
  delivery a lookup. A subscriber that may read resources but not components misses a resource spec's announcement
  and is a refresh behind. The Portal's watcher holds every permission the table names, so no Portal page is.
- **The streams are not an audit trail.** They are unreliable by construction — no ordering guarantee, no
  replay. What a step printed is the transcript in the store, and what changed is the `AuditLog`, which the
  same events write.

---

← [ADR012: Workflows](./adr012-workflows.md) · [Index](./README.md) · [ADR014: Input Provenance](./adr014-input-provenance.md) →
