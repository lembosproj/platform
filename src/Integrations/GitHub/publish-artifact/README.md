# Publish an artifact to Lembos

A GitHub Action that tells a Lembos platform about a build your workflow just pushed. It registers the
build as an **artifact** of the component it builds: identified by its content digest, labelled by its
tag, and with this workflow's repository, commit, ref and run recorded as its provenance. The build then
appears on the component's **Artifacts** tab in the Portal, where a release can pick it up.

```yaml
- uses: lembosproj/platform/src/Integrations/GitHub/publish-artifact@v1.0.0
  with:
    client-id: ${{ secrets.LEMBOS_CLIENT_ID }}
    private-key: ${{ secrets.LEMBOS_PRIVATE_KEY }}
    identity-url: ${{ vars.LEMBOS_IDENTITY_URL }}
    orchestrator-url: ${{ vars.LEMBOS_ORCHESTRATOR_URL }}
    component: ordering/order-api
    repository: ghcr.io/acme/apps/order-api
    digest: ${{ steps.build.outputs.digest }}
    tag: ${{ github.ref_name }}
```

Pin it to a platform release tag, and use the release your platform runs. Each release publishes the
program this action runs, built against that release's API. The action fetches it by the tag it is pinned
to, so a branch or a commit cannot be used: neither names a published program.

The same step is in GitHub Marketplace as [`lembosproj/lembos-action`](../lembos-action/README.md), with
`command: publish-artifact`, and that is the one to use in a new workflow: it takes a release's major tag,
such as `@v1`, and later commands too. This one stays for workflows that use it from this repository.

## Before the first run

**1. A service account for your CI system**, such as one for your GitHub organisation, owned by the team
whose components it builds and given the **Maintainer** role. [A service account](../../README.md#a-service-account)
says how; it is the same for every CI system.

**2. Two repository secrets** (or organisation secrets, shared by every repository that publishes):

| Secret               | Value                                                     |
|----------------------|-----------------------------------------------------------|
| `LEMBOS_CLIENT_ID`   | The account's client id                                   |
| `LEMBOS_PRIVATE_KEY` | The whole downloaded `.pem`, BEGIN and END lines included |

The platform's two addresses are not secret. The example above keeps them as repository or organisation
**variables**, `LEMBOS_IDENTITY_URL` and `LEMBOS_ORCHESTRATOR_URL`.

Set all four at the organisation, with access for the repositories that publish, and no repository
configures anything of its own. The workflow still names them on the step, as above: GitHub hands an action
no secrets or variables it was not passed.

## Inputs

| Input              | Required    | Description                                                                                 |
|--------------------|-------------|---------------------------------------------------------------------------------------------|
| `client-id`        | yes         | The service account's client id                                                             |
| `private-key`      | yes         | The service account's private key, from a secret                                            |
| `identity-url`     | yes         | The Identity Server, e.g. `https://identity.lembos.example.com`                             |
| `orchestrator-url` | yes         | The Orchestrator API, e.g. `https://orchestrator.lembos.example.com`                        |
| `component`        | yes         | The component's qualified name as the Portal shows it, e.g. `ordering/order-api`, or its id |
| `repository`       | yes         | Where the build was pushed, without tag or digest                                           |
| `digest`           | yes         | The digest the push produced, `sha256:…` — the artifact's identity, so never a tag          |
| `tag`              | no          | The tag pushed with it; a label for people                                                  |
| `signature-ref`    | no          | Where the build's signature is, if the workflow signed it                                   |
| `sbom-ref`         | no          | Where the build's SBOM is, if the workflow produced one                                     |
| `registry-token`   | no          | A token for pulling the action's program; the job's own token by default                    |

Provenance is not an input. The action records `https://github.com/<owner>/<repo>` as the source,
`GITHUB_SHA` as the commit, `GITHUB_REF` as the ref and the run's URL as the build.

## Outputs

| Output        | Description                                                                  |
|---------------|------------------------------------------------------------------------------|
| `artifact-id` | The platform's id for the artifact; the same on every run of the same digest |
| `coordinate`  | `<repository>@<digest>`                                                      |

## What to expect

- **Re-runs are safe.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance. A retried job or a re-run workflow stays green.
- **One component per digest.** If the same bytes are already registered to another component, the step
  fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.
- **Failures say why.** A refusal fails the step with the platform's own error text, both in the log and as
  an annotation on the run. A missing permission, a group the account does not reach, an unknown component,
  a malformed digest and a key Identity has not confirmed each produce a different message.
- **Nothing to install.** The action downloads one self-contained program for the runner and checks it
  against the digest its release recorded. Linux and Windows runners are supported, x64 and ARM64; macOS
  runners are not. A second use in the same job reuses the download.

The program is `src/Integrations/Lembos.Integrations.Ci`, published by each release as
`ghcr.io/lembosproj/platform/ci:<version>`, one file per runner platform. GitLab and Azure Pipelines have
wrappers of their own beside this one; [Publishing from CI](../../README.md) lists them.
