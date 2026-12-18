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
  - [A pipeline asks for the reads a push needs](#a-pipeline-asks-for-the-reads-a-push-needs)
  - [What a push reads](#what-a-push-reads)
- [Design Details](#design-details)
  - [The command](#the-command)
  - [The CI step](#the-ci-step)
  - [Decisions this makes](#decisions-this-makes)
  - [What changes in the decisions in force](#what-changes-in-the-decisions-in-force)
- [Release Plan](#release-plan)
- [Dependencies](#dependencies)
- [Alternatives](#alternatives)

## Summary

An entity's documentation is read from the Markdown its team keeps in a repository, kept as a snapshot pinned to the
commit it read, shown in the entity's Docs tab, and searched across the Portal. That part is built, and decided in
[ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md).

What remains is to read a source again **when its ref is pushed to**, so a merge is shown without anyone asking. The
team's pipeline asks for it: a CI step, beside the one that publishes artifacts, tells the platform which repository
and ref were pushed and which files changed, and the platform reads again the documentation sources that change
touches.

## Motivation

A page is only as new as its last read. Without a push, a merge waits for somebody to press Read again, and until
then the Docs tab shows the documentation of the commit before.

### Goals

- A push to a documentation source's ref is shown within minutes, with nobody asking.
- A push reads only what it changed: the sources on that repository and ref whose folder holds a changed file.
- The pipeline names no entity. Which entity reads which folder is said once, on the entity's documentation source.
- It works for an installation the repository's host cannot reach, and from every CI system Lembos publishes a step
  for: GitHub Actions, GitLab CI/CD and Azure Pipelines.

### Non-Goals

- **A read on a schedule.** It would mostly read nothing new (ADR021).
- **A webhook from the repository's host.** It is a later caller of the same command (see Alternatives).
- **Telling the platform about pushed container images.** Builds already reach it through the CI step that publishes
  artifacts; a registry's own webhooks are a separate question.

## Proposal

### A pipeline asks for the reads a push needs

A team adds one step to the pipeline that runs on a push to the branch its documentation is read from. The step signs
in as the CI system's service account, as the artifact step does, and sends three things:

- **The repository**, as the pipeline knows it: `https://github.com/acme/payments`.
- **The ref** that was pushed: `main`.
- **The files the push changed**, from its commit before and its commit after, when the pipeline can work them out.

The platform asks for a read of each documentation source that the push touches. A read is the one already built: one
at a time per documentation, an ask made during a read starts the next, and a failed read keeps the documentation read
before (ADR021).

```yaml
- uses: lembosproj/lembos-action@v1
  with:
    command: refresh-documentation
    client-id: ${{ secrets.LEMBOS_CLIENT_ID }}
    private-key: ${{ secrets.LEMBOS_PRIVATE_KEY }}
    identity-url: ${{ vars.LEMBOS_IDENTITY_URL }}
    orchestrator-url: ${{ vars.LEMBOS_ORCHESTRATOR_URL }}
```

### What a push reads

| The push | Reads |
| --- | --- |
| Changes files under `docs/apis/orders-api/` | The sources on that repository and ref whose folder is `docs/apis/orders-api`, or holds it |
| Changes files in several documentation folders | Each source whose folder holds one of them, once |
| Changes no file in any documentation folder | Nothing; the step says so and succeeds |
| Comes with no changed files: a first push, a force push, or a pipeline that cannot work them out | Every source on that repository and ref |
| Names a repository or ref no source reads | Nothing; the step says so and succeeds |

A source whose folder is the repository's root holds every file. A source on another ref of the same repository is
not read: it shows another branch or tag, which this push did not change.

## Design Details

### The command

`refreshDocumentationOnPush(repository, ref, changedPaths)` is a mutation for machines, under a permission of its
own, `catalog:documentation:refresh`, which the Maintainer role holds and a CI system's service account is given. It
asks for the same reads the Docs tab's Read again does, for the sources a push touched.

- **The repository is matched by what it names, not how it is written.** `https://github.com/acme/payments`,
  `https://github.com/acme/payments.git` and `git@github.com:acme/payments.git` are one repository: host, owner and
  name, compared without case. A ref is matched as a branch or tag name, `refs/heads/` and `refs/tags/` taken off.
- **A folder is matched as a path prefix.** A changed path is normalised as a snapshot's paths are
  (`DocumentationSnapshot.Normalize`), and a source reads it when the path is under its folder.
- **It reaches every source on the repository and ref, whatever owns the entity.** Asking for a read changes no
  documentation and reads only what each source already names, with the credentials the source already uses; one
  repository commonly serves several teams. It does not reach any other source.
- **It answers how many reads it asked for**, for the pipeline's log, and never fails because nothing matched.
- **Many pushes in a row read each source once more, not once per push.** A read asked for while one runs is the
  next read; asking again while it waits adds nothing.

### The CI step

The step is a new command of the program the CI wrappers run (`src/Integrations`), published with every platform
release beside `publish-artifact`:

| CI system | Step | Repository and ref | Changed files |
| --- | --- | --- | --- |
| GitHub Actions | `lembosproj/lembos-action`, `command: refresh-documentation` | `GITHUB_SERVER_URL`, `GITHUB_REPOSITORY`, `GITHUB_REF_NAME` | The push event's `before` and `after`, compared in the checkout |
| GitLab CI/CD | The `refresh-documentation` component | `CI_PROJECT_URL`, `CI_COMMIT_REF_NAME` | `CI_COMMIT_BEFORE_SHA` and `CI_COMMIT_SHA` |
| Azure Pipelines | `LembosRefreshDocumentation@1` | `BUILD_REPOSITORY_URI`, `BUILD_SOURCEBRANCHNAME` | None by default; every source on the ref is read |

Each value can be given instead, for a pipeline whose repository is known by another address, or whose checkout is too
shallow to compare. A comparison that fails sends no changed files rather than failing the step.

### Decisions this makes

| Choice | Decided | Instead of |
| --- | --- | --- |
| Who says a push happened | The team's pipeline, in a CI step | A webhook from the repository's host, which must reach the platform |
| What the step names | The repository, the ref and the files changed | The entities, which the pipeline would have to keep in step with the catalog |
| What a push reads | The sources whose folder holds a changed file | Every source on the repository, most of which nothing changed |
| Who may ask | A permission of its own, across owners | Each entity's write permission, which a CI account seldom holds for every team that shares a repository |

### What changes in the decisions in force

- ADR021: a push asks for a read, through the CI step, of the sources its changed files touch.
- ADR006: `catalog:documentation:refresh`, held by the Maintainer role.

## Release Plan

1. The command and its permission, with the matching rules pinned by handler tests. Additive to the public schema, so
   it lands in a minor release.
2. The `refresh-documentation` step for GitHub Actions, GitLab CI/CD and Azure Pipelines, published with that release.
3. The Northwind sample's workflow runs the step, and lembos.dev's "Publish from CI" page shows it.

## Dependencies

- ADR021 (documentation, its sources, snapshots and reads).
- ADR006 (service accounts and permissions).
- The CI program and its wrappers in `src/Integrations`, and their marketplace releases.

## Alternatives

- **A push webhook from GitHub and GitLab.** No change to any pipeline, and shown seconds sooner. But the host must
  reach the platform, which many installations are not open to; each repository or organisation needs a secret
  registered and its signature checked; and Azure DevOps and other hosts each need their own. It would call the same
  command with what the push event already carries, so it can be added later for installations that can take it.
- **One inbound webhook for repositories and container registries.** Registries' events differ by provider (GitHub
  Packages, Amazon ECR through EventBridge, Azure Container Registry), each with its own signing, and builds already
  reach the platform through CI. Not needed for documentation.
- **The step names the entities to read.** Explicit, but every pipeline would need its list kept in step with the
  catalog, as entities are added, renamed and archived, while the source on each entity already says it.
- **Documentation published by the CI step with each artifact version.** A component's docs would then match the build
  each placement runs. But it covers only what CI builds, and the rest of the catalog would still need reading.
  Deferred ([LEP 0001](../0001-deferred-capability-register/README.md)): once a spec or definition can be kept as
  source code in its repository, its documentation is linked from there, and this is revisited then.
