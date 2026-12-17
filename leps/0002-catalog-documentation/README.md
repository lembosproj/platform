---
title: Documentation for Catalog Entities
status: implementable
authors:
  - '@craftsman-lembos'
owners:
  - '@craftsman-lembos'
project-areas:
  - craftsmen
creation-date: 2026-12-17
---

# LEP: Documentation for Catalog Entities

- [Summary](#summary)
- [Motivation](#motivation)
  - [Goals](#goals)
  - [Non-Goals](#non-goals)
- [Proposal](#proposal)
- [Design Details](#design-details)
- [Release Plan](#release-plan)
- [Dependencies](#dependencies)
- [Alternatives](#alternatives)

## Summary

A team's documentation stays in its repository, beside its code, as Markdown. A business domain, software system,
component, API, resource or blueprint names where its documentation is: a repository, a branch or tag, and a folder.
Lembos reads that folder through the source access it already has for blueprints (ADR018), keeps a snapshot of it
pinned to the commit it read, and shows it in the entity's **Docs** tab, searchable, beside everything else the
Portal knows about the entity.

So the documentation is where people already look for the entity, it is the version the team wrote, and it says
which commit it is. The same snapshot is what an agent reads later ([LEP 0004](../0004-agents-as-callers/README.md)).

## Motivation

The catalog says what a component is, who owns it, what it depends on, where it runs and how it stands. What it does
not have is how the team runs it: its runbook, its design notes, how to debug it, what its configuration means. A
description and a few links are all there is, and links lead to wikis that drift from the code.

Teams already write that documentation as Markdown in their repositories, where it is reviewed with the code. Lembos
can read it there rather than ask for a second copy.

### Goals

- An entity's documentation is shown in its Docs tab, read from the team's repository, with the commit it was read at.
- Reading it needs no new credential: a repository the platform can open for a blueprint, it can open for
  documentation.
- A source that cannot be read keeps the last good documentation, says why the read failed, and says when it last
  succeeded.
- Documentation from a team's repository can never run code in the Portal or a reader's browser.
- A person can search all the documentation they may read, and a search names the entity and the page.
- Whoever may read an entity may read its documentation, and nobody else.

### Non-Goals

- **Writing documentation in Lembos.** It is written and reviewed in the repository. The Portal reads it.
- **A site generator's output,** such as MkDocs, Docusaurus or Backstage TechDocs. Plain Markdown, rendered by the
  Portal.
- **Documentation for workload instances or environments.** The catalog's entities and blueprints first. An
  environment's documentation can follow the same design later.
- **Diagrams drawn from text,** such as Mermaid. A fenced block of one is shown as code. Drawing it is a later choice.

## Proposal

### Where documentation comes from

An entity's documentation source is three values: a Git repository, a ref (a branch or a tag), and a folder in it. It
belongs with the entity's description, tags and links in the catalog metadata, and is changed the same way, under the
entity's write permission. A blueprint has the same three values on the blueprint, not on its versions.

The folder's `index.md`, or else its `README.md`, is the first page. Every other `.md` file in the folder and below it
is a page, titled by its first heading and ordered by name, so a team orders pages the way it already would: `01-`,
`02-`.

### How it is read

A read runs as a workflow on the Worker, like a source check (ADR018), with the credential whose URL prefix covers the
repository. It checks out the folder at the ref, records the commit, and hands the pages and images to the
Orchestrator, which keeps the snapshot. The Orchestrator stays the only writer (ADR002).

A read is asked for when the source is set or changed, and when a person asks for one from the Docs tab. A push to the
ref asks for one too, once the Git hosts' webhooks are in (phase 3). Nothing reads on a schedule: documentation
changes when someone merges, which a push or a person's refresh already says, and a timer would mostly read nothing
new.

### How it is kept

A snapshot is the commit, the pages, the images it uses and a search index. It is kept in the store the platform
already keeps run transcripts in (ADR013): disk, an S3-compatible bucket or Azure Blob storage, encrypted, behind the
Orchestrator. The database keeps only what is listed and searched: each page's path, title and text for the search
index, and the snapshot's commit and when it was read.

A new snapshot replaces the last one only when a read succeeds. A failed read is recorded on the source: why it
failed, when, and when the last good read was. The Docs tab says so above the documentation it still shows.

### How it is shown

The Docs tab shows the pages in a list beside the open page, the commit and when it was read, and a link to the folder
in the repository. A link from one page to another in the folder opens it in the tab. A link elsewhere opens in a new
tab and says it leaves Lembos.

Markdown is rendered to HTML by the Orchestrator and sanitised before any browser sees it:

- **No raw HTML.** HTML written in the Markdown is shown as text.
- **No scripts or styles,** and no event attributes, from any source.
- **Links** are `https:` or `mailto:`, or a path inside the folder. Any other scheme is shown as text.
- **Images** come from the snapshot only. An image from another host is shown as its description, so the
  documentation cannot make a reader's browser call out.

### How it is searched

Search covers every page the person may read, across entities, through the database's full-text search over the
pages' text. A result names the entity, the page and the line it matched, and opens the page at it. The Portal's
search box gains a Documentation section beside entities.

### Who may read it

Documentation is read under the entity's read permission. A person who may read a component reads its documentation;
search leaves out what they may not read. Setting the source is under the entity's write permission. Asking for a read
is too.

## Design Details

### Limits

A folder is read up to limits, each a setting with a default: 500 pages, 2 MB for one page, 5 MB for one image, 50 MB
for a whole snapshot. A folder over a limit is not read, and the failure names the limit, so documentation is never
half shown.

### API

- `documentation` on each entity: its source, the commit, when it was read, the last failure if any, and its pages.
- `documentationPage(entity, path)`: one page's sanitised HTML and its headings.
- `searchDocumentation(text)`: matches with entity, page, heading and the matched text, paged as every list is.
- `setDocumentationSource` and `refreshDocumentation`: under the entity's write permission.

### Decisions this makes

| Choice | Decided | Instead of |
| --- | --- | --- |
| Where the source is set | Catalog metadata, beside links | A version's value, which only APIs and blueprints have |
| Which commit is shown | The last read of the ref | A commit pinned per version, which most entities do not have |
| When it is read | On setting and on request; on push in phase 3 | On a schedule, which mostly reads nothing new |
| Where snapshots live | The transcript store | The database, which would hold images and grow with every read |
| How Markdown becomes HTML | The server, sanitised, no raw HTML | The browser, which would run whatever sanitiser it was given |
| Who may read it | The entity's read permission | A permission of its own, which nobody would grant apart |

A push webhook from GitHub or GitLab, so a merge is shown within minutes, is a later addition. It changes when a read
is asked for, not what a read is.

### What changes in the decisions in force

- ADR018: a documentation read is a use of source access, by the same credentials and prefixes.
- ADR013: the transcript store also keeps documentation snapshots.
- ADR017: the Docs tab is a tab like the others, in the URL, with its four states.
- A new ADR, once built, for rendering content from a team's repository in the Portal: what is allowed and why.

## Release Plan

1. The source on catalog entities and blueprints, the read workflow, snapshots and the Docs tab.
2. Search.
3. A push webhook from GitHub and GitLab, so a merge is shown without anyone asking.

All of it is additive to the public schema, so it lands in minor releases. The source is new data, with a migration of
its own.

## Dependencies

- ADR018 (source access, the credentials and their prefixes, checks as workflows), ADR013 (the transcript store),
  ADR006 (read and write permissions), ADR017 (tabs and request states).

## Alternatives

- **Backstage TechDocs (MkDocs).** A rich site per entity, with themes and plugins. But each source needs a build
  with a Python toolchain, each build runs the repository's own configuration, and the output is HTML Lembos did not
  produce and cannot vouch for. Plain Markdown, rendered and sanitised by Lembos, is safer and enough for runbooks and
  design notes.
- **Documentation written in the Portal.** No repository needed, but a second place to keep in step with the code,
  reviewed by nobody who reviews the code.
- **Links only, as today.** Nothing to build, but a reader leaves Lembos to read, and nothing says which version of
  the documentation matches what runs.
- **A commit pinned per version.** Exactly right for an API spec version or a blueprint version, which could pin the
  documentation of the commit they were made from. It is left for later: most catalog entities have no versions, and
  a refresh on request or on push keeps the rest current.
- **Documentation published by the CI step with each artifact version.** A component's docs would then match the build
  each placement runs, and CI would push them with no source access. But it covers only what CI builds, and needs
  every team to change its pipeline. Deferred ([LEP 0001](../0001-deferred-capability-register/README.md)): once a
  spec or definition can be kept as source code in its repository, its documentation is linked from there, and this
  is revisited then.
