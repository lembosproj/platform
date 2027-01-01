# Lembos CI

[![Release](https://github.com/lembosproj/platform/actions/workflows/release.yml/badge.svg?branch=main)](https://github.com/lembosproj/platform/actions/workflows/release.yml)

A GitHub Action that runs a [Lembos](https://lembos.dev) platform command from your workflow. Each command
is chosen with `command` and takes the inputs listed for it below.

| Command                                           | What it does                                                       |
|---------------------------------------------------|--------------------------------------------------------------------|
| [`publish-artifact`](#publish-artifact)           | Registers a pushed build as an artifact of the component it builds |
| [`refresh-documentation`](#refresh-documentation) | Reads again the documentation that a push changed                  |

```yaml
- uses: lembosproj/lembos-action@v1.0.0
  with:
    command: publish-artifact
    client-id: ${{ secrets.LEMBOS_CLIENT_ID }}
    private-key: ${{ secrets.LEMBOS_PRIVATE_KEY }}
    identity-url: ${{ vars.LEMBOS_IDENTITY_URL }}
    orchestrator-url: ${{ vars.LEMBOS_ORCHESTRATOR_URL }}
    component: ordering/order-api
    repository: ghcr.io/acme/apps/order-api
    digest: ${{ steps.build.outputs.digest }}
    tag: ${{ github.ref_name }}
```

Use the version of the platform release you run: `@v1.4.2` for a platform on 1.4.2. Each release of this
action carries the platform release of the same number, and runs the program that release published,
built against its API. `@v1` follows the newest 1.x release, which suits a platform that is kept up to
date.

## Before the first run

**1. A service account for your CI system**, such as one for your GitHub organisation, owned by the team
whose components it builds and given the **Maintainer** role.
[Publish from CI](https://lembos.dev/docs/use/ci) says how; it is the same for every CI system.

**2. Two repository secrets** (or organisation secrets, shared by every repository that uses the action):

| Secret               | Value                                                     |
|----------------------|-----------------------------------------------------------|
| `LEMBOS_CLIENT_ID`   | The account's client id                                   |
| `LEMBOS_PRIVATE_KEY` | The whole downloaded `.pem`, BEGIN and END lines included |

The platform's two addresses are not secret. The example above keeps them as repository or organisation
**variables**, `LEMBOS_IDENTITY_URL` and `LEMBOS_ORCHESTRATOR_URL`.

Set all four at the organisation, with access for the repositories that use the action, and no repository
configures anything of its own. The workflow still names them on the step, as above: GitHub hands an action
no secrets or variables it was not passed.

## Inputs every command takes

| Input              | Required | Description                                                              |
|--------------------|----------|--------------------------------------------------------------------------|
| `command`          | yes      | The command to run, such as `publish-artifact`                           |
| `client-id`        | yes      | The service account's client id                                          |
| `private-key`      | yes      | The service account's private key, from a secret                         |
| `identity-url`     | yes      | The Identity Server, e.g. `https://identity.lembos.example.com`          |
| `orchestrator-url` | yes      | The Orchestrator API, e.g. `https://orchestrator.lembos.example.com`     |
| `registry-token`   | no       | A token for pulling the action's program; the job's own token by default |

GitHub is told that only `command` is required, because each command needs other inputs. The action checks
the inputs of the command it runs, and fails naming each one that is missing.

## publish-artifact

Tells the platform about a build your workflow just pushed. It registers the build as an **artifact** of
the component it builds: identified by its content digest, labelled by its tag, and with this workflow's
repository, commit, ref and run recorded as its provenance. The build then appears on the component's
**Artifacts** tab in the Portal, where a release can pick it up.

| Input           | Required | Description                                                                                 |
|-----------------|----------|---------------------------------------------------------------------------------------------|
| `component`     | yes      | The component's qualified name as the Portal shows it, e.g. `ordering/order-api`, or its id |
| `repository`    | yes      | Where the build was pushed, without tag or digest                                           |
| `digest`        | yes      | The digest the push produced, `sha256:…` — the artifact's identity, so never a tag          |
| `tag`           | no       | The tag pushed with it; a label for people                                                  |
| `signature-ref` | no       | Where the build's signature is, if the workflow signed it                                   |
| `sbom-ref`      | no       | Where the build's SBOM is, if the workflow produced one                                     |

Provenance is not an input. The action records `https://github.com/<owner>/<repo>` as the source,
`GITHUB_SHA` as the commit, `GITHUB_REF` as the ref and the run's URL as the build.

| Output        | Description                                                                  |
|---------------|------------------------------------------------------------------------------|
| `artifact-id` | The platform's id for the artifact; the same on every run of the same digest |
| `coordinate`  | `<repository>@<digest>`                                                      |

- **Re-runs are safe.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance. A retried job or a re-run workflow stays green.
- **One component per digest.** If the same bytes are already registered to another component, the step
  fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.

## refresh-documentation

Tells the platform that a branch or tag was pushed and which files changed. The platform reads again the documentation
kept in those files' folders, so a merge shows in the Docs tabs within minutes. Which entity reads which folder is set
on the entity in the Portal; the workflow names none.

```yaml
on:
  push:
    branches: [main]

jobs:
  documentation:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: lembosproj/lembos-action@v1
        with:
          command: refresh-documentation
          client-id: ${{ secrets.LEMBOS_CLIENT_ID }}
          private-key: ${{ secrets.LEMBOS_PRIVATE_KEY }}
          identity-url: ${{ vars.LEMBOS_IDENTITY_URL }}
          orchestrator-url: ${{ vars.LEMBOS_ORCHESTRATOR_URL }}
```

| Input           | Required | Description                                                                                      |
|-----------------|----------|--------------------------------------------------------------------------------------------------|
| `repository`    | no       | The Git repository that was pushed to; this workflow's own by default                            |
| `ref`           | no       | The branch or tag that was pushed; this workflow's own by default. Another needs `changed-files` |
| `changed-files` | no       | The files the push changed, one per line, from the repository's root; compared by default        |

- **`fetch-depth: 0` lets the action work out the files.** It compares the commit before the push with the one after,
  and the default checkout holds only the last. When it cannot compare them, as on a first push or a force push, it
  says why, and everything read from this repository at this ref is read again.
- **A push that touched no documentation succeeds** and reads nothing.
- **Each run tells only its own push.** Do not cancel this job for a newer one with `concurrency`, and run it again when
  it fails, or press Read again in the Docs tab.
- **It reads for every team.** The account needs `catalog:documentation:refresh`, which **Maintainer** holds, and no
  reach over the entities' owners.

It sets no outputs.

## What to expect

- **Failures say why.** A refusal fails the step with the platform's own error text, both in the log and as
  an annotation on the run. A missing permission, a group the account does not reach, an unknown component,
  a malformed digest and a key Identity has not confirmed each produce a different message.
- **Nothing to install.** The action downloads one self-contained program for the runner and checks it
  against the digest its release recorded. Linux and Windows runners are supported, x64 and ARM64; macOS
  runners are not. A second use in the same job reuses the download.
- **Outputs per command.** Each command sets its own outputs, listed with it above; the outputs of the
  other commands are empty.

The action is built from
[`src/Integrations/GitHub/lembos-action`](https://github.com/lembosproj/platform/tree/main/src/Integrations/GitHub/lembos-action)
in the platform's repository, where issues and changes go; each platform release publishes it here. The
program is `src/Integrations/Lembos.Integrations.Ci`, published as `ghcr.io/lembosproj/platform/ci:<version>`,
one file per runner platform. GitLab and Azure Pipelines have steps of their own in their own catalogs;
[Publish from CI](https://lembos.dev/docs/use/ci) lists them.
