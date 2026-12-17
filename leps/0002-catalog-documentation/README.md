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

An entity's documentation is read from the Markdown its team keeps in a repository, kept as a snapshot pinned to the
commit it read, and shown in the entity's Docs tab. That part is built, and decided in
[ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md).

What remains is to **search** all the documentation a person may read, and to read a source again **when its ref is
pushed to**, so a merge is shown without anyone asking.

## Motivation

Documentation in a Docs tab is found by somebody who already knows which entity to open. A person looking for how to
rotate a certificate, or which service owns an error, does not. And a page is only as new as its last read: without a
push, a merge waits for somebody to press Read again.

### Goals

- A person can search all the documentation they may read, and a search names the entity and the page.
- Search leaves out what the person may not read.
- A push to a documentation source's ref is shown within minutes, with nobody asking.

### Non-Goals

- **Search over anything but documentation.** Entities are already found by name in the Portal's search box.
- **Ranking learned from use.** The database's own full-text ranking is enough to start.

## Proposal

### How it is searched

Search covers every page the person may read, across entities, through the database's full-text search over the
pages' text. A result names the entity, the page and the line it matched, and opens the page at it. The Portal's
search box gains a Documentation section beside entities.

The database keeps each page's path and title today. Search adds its text, which the snapshot's Markdown in the store
already holds: a page's text is taken as it is recorded, and the snapshots read before search ships are indexed from
the store once, with no source read again.

### Who may search it

Documentation is read under its entity's read permission (ADR021), and search follows: a result is listed only where
the person may read its entity. Narrowed in SQL by the types the person may read, then each result asked of its entity.

### How a push asks for a read

A push webhook from GitHub or GitLab asks for a read of every documentation source whose repository and ref the push
names. It changes when a read is asked for, not what a read is: the read is the one built, one at a time per
documentation.

## Design Details

### API

- `searchDocumentation(text)`: matches with entity, page, heading and the matched text, paged as every list is.

### Decisions this makes

| Choice | Decided | Instead of |
| --- | --- | --- |
| Where the index lives | The database's full-text search | A search engine, which would be another service to run |
| Where a page's text comes from | The snapshot, as it is recorded | A read of the source again |
| When a push is shown | A read asked for by the push | A read on a schedule, which mostly reads nothing new |

### What changes in the decisions in force

- ADR021: documentation is searched, and a push asks for a read.

## Release Plan

1. Search.
2. A push webhook from GitHub and GitLab, so a merge is shown without anyone asking.

Both are additive to the public schema, so they land in minor releases. A page's text is new data, with a migration
of its own.

## Dependencies

- ADR021 (documentation, its snapshots and its reads), ADR006 (read permissions), ADR017 (the Portal's search box).

## Alternatives

- **A search engine beside the database.** Better ranking, but another service to run, back up and keep in step with
  every read, for a corpus of runbooks and design notes.
- **Documentation published by the CI step with each artifact version.** A component's docs would then match the build
  each placement runs, and CI would push them with no source access. But it covers only what CI builds, and needs
  every team to change its pipeline. Deferred ([LEP 0001](../0001-deferred-capability-register/README.md)): once a
  spec or definition can be kept as source code in its repository, its documentation is linked from there, and this
  is revisited then.
