---
title: Documentation for Catalog Entities
status: implemented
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

An entity's documentation is read from the Markdown its team keeps in a repository, and read again when the team's
pipeline says that a push changed it. That is built, and decided in
[ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md).

The step is also shown to a team that has not used it: in the sample organisation's own workflow, and on lembos.dev's
"Publish from CI" page. The sample's step is commented out until there is a live Lembos for it to call.

## Motivation

A team finds the `refresh-documentation` step only if it reads the READMEs in `src/Integrations` or a marketplace
listing. Without the step, a merge waits for somebody to press Read again.

### Goals

- The Northwind sample shows a merge in its Docs tabs with nobody asking.
- lembos.dev's "Publish from CI" page shows the step for GitHub Actions, GitLab CI/CD and Azure Pipelines.

### Non-Goals

- **Any change to the command or the step.** They are ADR021's.

## Proposal

The Northwind sample's workflow runs the step on a push to the branch its documentation is read from, and the page
shows the step beside the one that publishes artifacts, with what each CI system needs to work out the files a push
changed.

## Design Details

- **The sample's workflow** uses `lembosproj/lembos-action` with `command: refresh-documentation`, after a checkout with
  `fetch-depth: 0`: GitHub's default checkout has no commit to compare with, and every source on the branch would be
  read on every push. Its service account holds the Maintainer role, or a role with `catalog:documentation:refresh`.
- **The page** says what `src/Integrations/README.md` says of the step: its inputs, the permission, and that a push whose
  files are not known reads every source on that repository and ref.

## Release Plan

After the platform release that first publishes the step: a wrapper runs the program of the release its version names,
and an earlier one has no such command.

1. The Northwind sample's workflow.
2. lembos.dev's "Publish from CI" page.

## Dependencies

- A platform release that publishes the step to the three marketplaces.

## Alternatives

- **The READMEs alone.** They are where a marketplace sends a reader, but lembos.dev is where a team starts, and each
  wrapper links to its page for the setup.
