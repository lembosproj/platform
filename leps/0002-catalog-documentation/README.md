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
commit it read, shown in the entity's Docs tab, and searched across the catalog. That part is built, and decided in
[ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md).

What remains is to read a source again **when its ref is pushed to**, so a merge is shown without anyone asking.

## Motivation

A page is only as new as its last read. Without a push, a merge waits for somebody to press Read again, and until
then the Docs tab shows the documentation of the commit before.

### Goals

- A push to a documentation source's ref is shown within minutes, with nobody asking.
- A push reads only what it names: the sources of that repository and that ref.

### Non-Goals

- **A read on a schedule.** It would mostly read nothing new (ADR021).
- **Pushes from hosts other than GitHub and GitLab.** Others can follow the same shape.

## Proposal

### How a push asks for a read

A push webhook from GitHub or GitLab asks for a read of every documentation source whose repository and ref the push
names. It changes when a read is asked for, not what a read is: the read is the one built, one at a time per
documentation.

## Design Details

### Decisions this makes

| Choice | Decided | Instead of |
| --- | --- | --- |
| When a push is shown | A read asked for by the push | A read on a schedule, which mostly reads nothing new |

### What changes in the decisions in force

- ADR021: a push asks for a read.

## Release Plan

1. A push webhook from GitHub and GitLab, so a merge is shown without anyone asking.

It is additive to the public schema, so it lands in a minor release.

## Dependencies

- ADR021 (documentation, its snapshots and its reads), ADR020 (webhooks).

## Alternatives

- **Documentation published by the CI step with each artifact version.** A component's docs would then match the build
  each placement runs, and CI would push them with no source access. But it covers only what CI builds, and needs
  every team to change its pipeline. Deferred ([LEP 0001](../0001-deferred-capability-register/README.md)): once a
  spec or definition can be kept as source code in its repository, its documentation is linked from there, and this
  is revisited then.
