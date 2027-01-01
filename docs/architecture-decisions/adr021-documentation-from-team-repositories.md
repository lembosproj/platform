---
id: adr-021
title: "ADR021: Documentation from Team Repositories"
# prettier-ignore
description: Architecture Decision Record (ADR) for showing a catalog entity's or a blueprint's documentation in the Portal, read from the Markdown its team keeps in a repository — where the source is set, how it is read, kept and searched, and what HTML a page may become.
---

## Context

The catalog says what a component is, who owns it, what it depends on and where it runs. How a team runs it — its
runbook, its design notes, what its configuration means — is kept elsewhere, usually as Markdown in the team's
repository, beside the code and reviewed with it. A description and a few links are all the catalog had, and links lead
to wikis that drift from the code. Five forces shape how that documentation is shown in Lembos.

**The documentation already has a home.** It is written and reviewed in the repository. A second copy written in the
Portal would be kept in step by nobody who reviews the code.

**A private repository needs a credential.** The platform already opens private repositories for blueprints, by the
credentials whose URL prefixes cover them ([ADR018](./adr018-connection-checks-and-source-access.md)). A second way to
open a repository would be a second set of secrets to rotate.

**Markdown from a team's repository is input the platform did not write.** Rendered as it comes, it can carry HTML, a
script, a link to `javascript:` or an image that makes the reader's browser call another host.

**A repository can be large, and a read can fail.** A host is down, a branch is deleted, a token is revoked. A reader
should still see the documentation read last, and be told that it is not the newest.

**The Orchestrator is the only writer** ([ADR002](./adr002-system-design.md)), and the Worker is what fetches from
Git.

---

## Decision

### The source is set on the entity, not on a version

An entity's documentation source is three values: a Git repository, as it is cloned, a branch or tag, and a folder in
it, the repository's root when empty. Business domains, software systems, components, APIs, resources and blueprints
each have one. A blueprint's is the blueprint's, not a version's.

The source and what was read from it are one aggregate, `Documentation`, one per entity, named by an `EntityRef` to it
rather than kept in the entity's metadata. The Worker records every read there, and a read recorded on the entity
would contend with its owner's edits on the entity's concurrency token.

A source is set, and a read asked for, under the entity's own **write** permission and with reach to its owner
([ADR006](./adr006-three-layer-authorization.md)): `setComponentDocumentationSource`,
`refreshComponentDocumentation`, and the same pair for each type. A command per type, because a request declares one
permission. Documentation is read under the entity's **read** permission, through its `documentation` and
`documentationPage` fields: nobody grants a permission to read documentation apart from the entity it is about.

Pinned per version was the other choice, and it is exact for an API's spec version or a blueprint's version. Most
catalog entities have no versions, so what is shown is the last read of the ref, with the commit it found.

### A read is asked for as a check is asked for

A read is asked for when a source is set or changed, when a person asks from the Docs tab, and when a pipeline says
that the source's ref was pushed to (below). Nothing reads on a schedule: documentation changes when somebody merges,
and a timer would mostly read nothing new.

The asking follows the rule for checks ([ADR018](./adr018-connection-checks-and-source-access.md)).
`ReadRequestedAt` holds the last ask that no read has ended for. The ask maps to a trigger handled in the
Orchestrator, one at a time per documentation (`WorkflowTriggerMap`, [ADR007](./adr007-execution-and-synchronization.md)),
which starts a read where none runs: it gives the read an id (`ReadId`) and remembers the last ask it covers. The
read's end closes the asks it was made for. An ask made while it ran is about a change it may not have seen, so it
stays open, and the end asks for the next read. A read running for half an hour is taken for lost and the next one is
made: a Worker that died mid-read records nothing, and without that the documentation would read as being read for
ever.

Every answer names the read it is for. An answer for a read that is not the one running — a retry of one already
recorded, a read replaced since — records nothing, so an activity's retry is safe (ADR007). A read of a source that
was changed while it ran takes nothing, records no failure, and is followed by a read of the new source.

### A team's pipeline says what a push changed

The pipeline that runs on a push has a CI step, `refresh-documentation`, beside the one that publishes artifacts
(`src/Integrations`). It sends the repository, the ref and the files the push changed, and
`refreshDocumentationOnPush` asks for a read of each source the push touched. The pipeline is who says it, because
one that publishes artifacts already reaches the platform, and the repository's host may not.

- **The step names no entity.** Which entity reads which folder is said once, on its source. A source is touched when
  it reads that repository at that ref and its folder holds a changed file. The repository's root holds every file,
  and `docs/api` does not hold `docs/apis/orders.md`.
- **A repository is matched by what it names, not by how it is written** (`GitRepositoryName`): the host and the path,
  compared without case, the same over HTTPS and SSH and with or without `.git`. A ref is matched as a branch or a tag,
  with `refs/heads/` or `refs/tags/` taken off. The step sends the whole ref where the CI system gives it: Azure
  Pipelines' short name for `release/1.2` is `1.2`.
- **Files that are not known read everything on the ref.** A first push, a force push, a checkout too shallow to
  compare, a ref other than the pipeline's own and a push of more than 10,000 files send none. The step says why and succeeds: a read too many costs less
  than a pipeline that fails for its documentation.
- **Nothing touched is a success**, with zero reads, so a repository's pipeline has the step whether or not anything
  reads that push.
- **Many pushes in a row are one more read**, not one each, by the rule for asks above.
- **It reaches every source on the repository and ref, whoever owns the entity,** under a permission of its own,
  `catalog:documentation:refresh` ([ADR006](./adr006-three-layer-authorization.md)). One repository serves several
  teams, and a CI system's account seldom has the write permission and the reach for all of them. Asking changes no
  documentation, and reads only what each source already names, with the credential it already uses.

The matching is pinned by `DocumentationOnPushTests`, and the comparison of commits by `ChangedFilesTests`.

### The Worker reads, through source access

A read is a Temporal workflow, `ReadDocumentationWorkflow`, started on the tool-neutral queue. Its one activity runs on
the module fleet's check queue, which fetches from Git for every Terraform check and never waits for a tool step. It:

1. asks the Orchestrator what the read checks out, and up to which limits;
2. checks out the ref one commit deep, with the credential `issueDocumentationCredential` hands it — the one the
   longest covering prefix names, as for a blueprint's source, and audited on the credential the same way. It is named
   by the documentation and the read, never by a URL, and answered only while that read runs;
3. takes the folder's Markdown pages and the images in it, and nothing else, following no symbolic link, since a link
   checked out of a repository can point anywhere on the Worker;
4. sends the files to the Orchestrator in batches of up to four megabytes (`stageDocumentationFiles`), then records
   the commit and the list of files (`recordDocumentationRead`).

A ref, a folder or a credential that fails, and a folder over a limit, are the read's answer, recorded as its failure
with the message the fetch or the limit gave. Only a failure to reach the Orchestrator escapes, for the activity's
retry; a read whose retries run out is recorded as failed by the workflow. The checkout is deleted when the activity
ends, as every fetch's is.

A page is a file ending in `.md`, titled by its first heading, or by its file name where it has none. The folder's
`index.md`, or else its `README.md`, is listed first, and every other page by path, so a team orders pages as it
already would, with `01-` and `02-`.

### Limits, so documentation is never half shown

A folder is read up to four limits, each a setting under `platform:documentation` with a default: 500 pages, 2 MB for
one page, 5 MB for one image, 50 MB for the folder. A folder over any of them is not read at all, and the failure names
the limit. The Worker checks them while it reads; the Orchestrator holds a snapshot to them again when it is recorded.

### A snapshot is kept in the transcript store, and replaces the last only on success

A snapshot is the commit, the source it was read from, when, and its files. The files are kept encrypted in the store
the platform keeps transcripts in ([ADR013](./adr013-observability.md)) — disk, an S3-compatible bucket or an Azure Blob
container — under the documentation and the read, each at a number rather than at a path a repository chose. The
database keeps the list: each file's path, its title and its size. Files are written while a read runs, under that
read, so nothing is shown before the read is recorded, and a file sent again replaces itself.

A read that succeeds becomes the snapshot and clears the last failure. A read that fails is recorded beside the
snapshot — why, when and of which source — and the snapshot stays. Removing the source removes the snapshot: nothing
says the documentation is still the entity's, and its files are removed from the store with it. A read's start removes
what earlier reads left in the store, keeping the snapshot shown and a read it replaces, which may still be recorded.

### Markdown becomes HTML on the server, and only safe HTML

A page is rendered each time it is read, by the Orchestrator, with Markdig, so a change to what is allowed applies to
every page at once. What it may become is decided there, before any browser sees it:

- **No HTML from the page.** Raw HTML is not parsed, so it is shown as text. Only CommonMark with tables, task lists,
  strikethrough, autolinks, heading ids and GitHub's alerts (`> [!NOTE]`) is used. An alert is a box whose class is
  `markdown-alert-` and the kind's letters, so a page names no attribute and no class of the Portal's own; the five
  kinds GitHub has are styled, any other is a neutral box. Front matter is left out of the page. Never Markdig's
  generic attributes, which would let a page write any attribute, an event handler among them. What remains is the HTML Markdig writes, whose text and URLs it escapes.
- **Links** stay links only to `https:`, to `mailto:`, to a heading of the page, or to another page of the folder. A
  link to another page, or to a heading, points where the caller says, through `pageHref`, a path or a query on the
  caller's own site; one naming another host is not used, and without one a link is the page's path, written `./`
  and escaped part by part, so a file named `javascript:x.md` is no scheme. Heading ids start `doc-`, so a page cannot
  take an id the reader's page uses. A link leaving Lembos opens in a new tab and says so. A link to anything else —
  another scheme, a path outside the folder, a file that is no page — is shown as its text.
- **Images** are shown only from the snapshot, as `data:` addresses, so a page cannot make a reader's browser call
  another host. An image from anywhere else is shown as its description. An SVG is shown as an image, where a browser
  runs no script in it.

The rules are pinned by `MarkdownPageTests`.

### Mermaid diagrams are drawn in the browser, strictly

A fenced `mermaid` block is sent as code, like any other, and the Docs tab draws it once the page is shown, with
Mermaid's own library: no renderer exists for the server, and a diagram is the one thing in a runbook a reader looks for
first. Mermaid runs in its `strict` mode, which encodes the tags in labels, allows no click handlers and lets a
diagram's own `%%{init}%%` change none of the settings that make it strict. It is a bundle of its own, `diagrams.min.js`,
with each type of diagram a chunk, so only a page with a diagram downloads it. A diagram that does not parse, or a
browser that cannot load the bundle, keeps the code, which is still readable. A drawing keeps its source, so a change of
theme draws it again without a read. A diagram opens larger, with zoom, in a modal the script makes inside the
diagram's own block, where Blazor's markup does not reach.

Every other fenced block is shown, the same way, in the Portal's read-only editor, highlighted by its fence's language:
the catalog's own (JSON, YAML, XML, Protobuf, GraphQL, HCL) and the ones runbooks are mostly written in (shell,
Dockerfile, C#, Java, Kotlin, JavaScript, TypeScript, Python, Go, SQL, TOML, PowerShell), each a chunk a page fetches
only when it shows one. A language not among them is shown as plain text in the editor, and a block whose grammar does
not load stays the plain code it was. Pinned by the bundle's browser test (`JsPackages/test`).

### Search, in the database's full-text search

Documentation is searched from the Portal's search, in the bar ([ADR017](./adr017-portal-page-conventions.md)), with
what else the person may read, or from a Docs tab's own search, which looks through that entity's documentation alone
and can be widened to everything. A match names the page, the heading it is under, the line it matched with the
words marked, the commit the page was read at, and every entity that shows the page; it opens the entity's Docs tab at
that heading, with the words marked on the page.

- **A page several entities show is one match.** Two entities may read one folder of one repository, from different
  roots. A match is grouped by the file in the repository at the commit read, and the section in it, and names each
  entity with the page's path in that entity's documentation, which opens it there.
- **`searchDocumentation(text, subjectId)`** searches one entity's documentation when the id is given, as the Docs tab
  asks.

- **An index of sections, written with the snapshot.** Each page is split at its headings, parsed as it is rendered,
  so a section's anchor is its heading's id on the page. A row per section holds the page's path and title, the
  heading, its anchor, where the section is in the snapshot, and its words' stems, from its text without Markdown's
  marks and without a diagram's source. The rows are rewritten in the same save that takes a snapshot, and removed
  with the source, so search never names a page that is not shown. They are no aggregate: written whole from the
  snapshot, read only by search.
- **Stems in the database, text in the store.** A row is written with its section's text, and a trigger makes the
  `tsvector` from it as the row is written, then empties the text; a check refuses a row that keeps any. So the
  database holds each word's stem and its positions, and the text stays encrypted in the store, as the snapshot does.
  The line a match shows is read from the store: the page of each match returned, once, a few at the same time, for
  the page of results asked for and no more. A page the store does not have, or cannot open, gives a match with no
  line, never a failed search.
- **Postgres's full-text search.** The `tsvector` column has a GIN index. A heading and its page's title weigh more
  than the text. A search is read with `websearch_to_tsquery`, so a word matches its other forms, a "quoted phrase"
  matches those words together, and `-word` leaves out the sections with it. The best 500 matches by `ts_rank` are
  read and paged by rank. The handler tests' SQLite has none of this, keeps the text and matches each word in it;
  the integration suite, on a started platform, proves the Postgres half: a match, no text kept, a match the reader
  may not read left out, and the pages counting only the rest.
- **In the installation's language, a setting.** `platform:documentation:searchLanguage` names the Postgres text
  search configuration words are stemmed and stop words dropped with: `english` unless set, any language Postgres
  has a configuration for, or `simple`, which finds a word only as it is written, for documentation in several
  languages. Each row carries the language it was indexed in, which the trigger reads. On the next start after the
  setting changed, the rows of any other language are removed, and their documentation is indexed again from the
  store, with no repository read again; a search reads only the rows in the language set now. A setting rather
  than `english` alone, because a team writes in its own
  language; rather than `simple` alone, because most documentation is in one language, and a reader searching for
  "deploy" expects "deploying".
- **Under the reader's permissions.** `searchDocumentation` is under reading components, which every role a person
  holds that reads the catalog grants, because a query declares one permission. Each match is held to its own
  entity's read permission besides, in SQL, so a blueprint's documentation is found only by a reader of blueprints.
- **What search finds can be read as Markdown.** `documentationPageText(subjectId, path)` answers with one page as its
  team wrote it, its entity and the commit, so a tool or an AI agent that quotes the page can say where it is from. It is
  under the same two permissions as search, and answers null for an entity the reader may not read, as for a page that
  does not exist. It is not the page's HTML, which is made for a browser.
- **Snapshots read before search** have no rows, and are indexed once, on the Orchestrator's start, from the store,
  with no source read again.

### The Docs tab

Each of the six entities' pages has a Docs tab ([ADR017](./adr017-portal-page-conventions.md)). It lists the pages
beside the one open, with the open page's headings under them, and says above them which commit was read, when, and
from where, with a link to the folder in the repository where its host is GitHub or GitLab. The page open is in the
URL (`?tab=docs&doc=…`), so a link names a page, and a link between pages is an address on the same page. A read asked
for or running is shown as one, a failed read is said above the documentation read before, and a source changed and
not yet read is said too. The tab follows its entity, under which the documentation announces each change
([ADR013](./adr013-observability.md)).

The pages, the page and, on a wide screen, the page's headings are columns, each scrolling by itself inside the tab's
box, and a handle between each pair resizes the one beside the page, kept in the browser. The heading of the section
being read is marked in the headings as the reader scrolls. On a phone they are one
column. A table wider than the page scrolls sideways in a box of its own, which the renderer puts around every table.
A page opened from a search marks the words it looked for (`?mark=`), opens at the first of them in the section
matched, and has a bar with which of them is current and the way to the one before and after; the marks come off when
another page is opened. A diagram opened larger fits the window by its width or its height, zooms around the pointer
with a pinch or Ctrl and the wheel, and is dragged when it is larger than the window.

---

## Consequences

### Positive

- Documentation is read where a reader already looks for the entity, in the version the team reviewed, and says which
  commit it is.
- A repository the platform opens for a blueprint, it opens for documentation, with no new credential and an audit row
  per read.
- A merge is shown within minutes where the pipeline has the step, with no webhook to register and nothing for the
  repository's host to reach.
- A source that cannot be read keeps the last good documentation, and the tab says why and since when.
- Markdown from any repository cannot run code in a reader's browser or make it call another host, and a change to the
  rules applies to every page without a read.
- A snapshot's size is bounded, and never grows the database.
- Search keeps the pages' text encrypted. The database holds no line of it, and whoever reads the store's files reads
  no page without the platform's key.

### Negative

- **A merge is shown only where a pipeline says so.** A repository whose pipeline lacks the step shows the ref as it
  was at the last read, which may be days old, until somebody asks. The tab says when it was read.
- **A pipeline that does not finish loses what its push changed.** Each run sends its own push's files, so a run that
  fails, or that the CI system cancels for a newer push, as GitLab does by default, leaves its documentation unread
  until those files change again or somebody asks.
- **Comparing a push needs its history.** A checkout without the commit from before the push, which is GitHub's
  default, and Azure Pipelines, which does not name that commit, read every source on the ref on every push, unless
  the pipeline fetches the history or names the files itself.
- **Two addresses of one repository that differ in more than form do not match.** Azure Repos' SSH address has another
  host and path than its HTTPS one, so a source set by it is touched only when the step is given that address.
- **Whoever holds the refresh permission can ask for a read of any team's documentation,** one at a time for each. It
  costs the Worker's time and shows nothing that was not already the source's.
- **The database says which words a page holds.** Full-text search needs the words where the database can read them,
  so each section's stems and their positions are in it, unencrypted, though no readable text is. Whoever may read the
  database can tell that a page holds a word, a name or a host, and roughly in what order, for every entity's
  documentation, private repositories' included. Removing the source removes the rows.
- **Each search reads from the store.** The line a match shows is read from its page in the store: up to one page of
  results' pages per search, a few at the same time, each decrypted. A slow store makes a slow search, and a page the
  store lost is found without its line.
- **Search is in one language at a time.** A page in another language is matched only by the words it shares with
  that language's stems; `simple` matches every language alike, and stems none.
- **Search reads the best 500 matches.** A search wider than that shows its best 500, and a reader narrows it with more
  words.
- **A reader of blueprints alone cannot search.** The query is under reading components; such a reader still reads
  each blueprint's Docs tab.
- **Plain Markdown and Mermaid only.** A site generator's output, front matter, admonitions and diagrams in any other
  text format are not rendered.
- **Mermaid runs in the reader's browser.** Its strict mode is what stands between a team's diagram and the page, so a
  flaw in Mermaid's own sanitising is a flaw here, and its updates are taken as the editor's are. Its chunks add about
  3 MB to the Portal's files, downloaded only by a page that draws a diagram.
- **A page is rendered on every view,** with its images read from the store and sent inline. A page with many large
  images is a large answer.
- **A folder over a limit shows nothing new** until it is split or the limit raised, which is the installation's to do.
- **Images outside the folder are not shown,** though a repository's Markdown often points at a shared `assets/`
  folder. The folder is the boundary of what is read.
- **A command per type of entity.** Six pairs of mutations, because a request declares one permission.
- **Whoever may write an entity may point its documentation at any repository the platform's credentials open.**
  Source access was a blueprint author's; a documentation source makes it every catalog writer's, for the Markdown and
  images of one folder, shown to whoever may read the entity. A credential's prefixes are what bound it: a repository
  no credential covers is read only if it is public.

### Rejected alternatives

- **Backstage TechDocs (MkDocs).** Each source would need a build with a Python toolchain that runs the repository's
  own configuration, and its HTML is not Lembos's to vouch for.
- **Documentation written in the Portal.** A second place to keep in step with the code, reviewed by nobody who
  reviews the code.
- **Rendering in the browser.** It would run whatever sanitiser the browser was given, after the HTML had reached it.
  Mermaid is the exception, because its drawings have no renderer on the server, and it draws only inside a page whose
  HTML the server already made safe.
- **Snapshots in the database.** It would hold images and grow with every read.
- **Rendered HTML kept with the snapshot.** No render per view, but a change to what is allowed would need every
  source read again.
- **A read on a schedule.** It would mostly read nothing new.
- **A push webhook from the repository's host.** No change to any pipeline, and seconds sooner. But the host must reach
  the platform, which many installations are not open to; each repository or organisation needs a secret registered and
  its signature checked; and each host needs its own. It would send the same command, so it can be added for the
  installations that can take it.
- **One inbound webhook for repositories and container registries.** Registries' events differ by provider, each signed
  its own way, and builds already reach the platform through CI.
- **A CI step that names the entities to read.** Every pipeline's list would have to be kept in step with the catalog,
  while the source on each entity already says it.
- **The text in the database.** Simpler, with the line beside the match, but every page readable by whoever reads the
  database, while the snapshot it came from is encrypted.
- **A generated `tsvector`.** It would need the text in a column to be made from, and a generated column cannot take
  its language from a setting.
- **A search engine beside the database.** Better ranking, but another service to run, back up and keep in step with
  every read, for a corpus of runbooks and design notes.
- **An index by page.** Simpler, but a match could not say which heading it is under, nor open the page there.
- **A permission of its own to read documentation.** Nobody would grant reading an entity's documentation apart from reading the entity.

---

← [ADR020: Webhooks and the Event Catalog](./adr020-webhooks-and-the-event-catalog.md) · [Index](./README.md)
