# Publish an artifact to Lembos from Azure Pipelines

An Azure Pipelines steps template that tells a Lembos platform about a build your pipeline just pushed. It
registers the build as an **artifact** of the component it builds: identified by its content digest,
labelled by its tag, and with this run's repository, commit, branch and run recorded as its provenance.
The build then appears on the component's **Artifacts** tab in the Portal, where a release can pick it up.

The same step is a task, `LembosPublishArtifact@1`, in the Lembos extension in the Visual Studio Marketplace
([extension/overview.md](extension/overview.md)); an organisation that installs it needs neither this
template nor a GitHub service connection. The template is for an organisation that does not install
extensions, and needs `bash` on its agents. It is for artifacts alone: reading documentation again after a push is the
extension's `LembosRefreshDocumentation@1`.

```yaml
resources:
  repositories:
    - repository: lembos
      type: github
      name: lembosproj/platform
      ref: refs/tags/v0.3.0
      endpoint: github

variables:
  - group: lembos

steps:
  - bash: |
      docker buildx build --push --metadata-file meta.json --tag acme.azurecr.io/apps/order-api:$(Build.BuildNumber) .
      echo "##vso[task.setvariable variable=IMAGE_DIGEST]$(jq -r '."containerimage.digest"' meta.json)"
    displayName: Build and push

  - template: src/Integrations/AzureDevOps/publish-artifact.yml@lembos
    parameters:
      version: v0.3.0
      component: ordering/order-api
      repository: acme.azurecr.io/apps/order-api
      digest: $(IMAGE_DIGEST)
      tag: $(Build.BuildNumber)
```

Pin the repository resource to a platform release tag, and use the release your platform runs. Each
release publishes the program this template runs, built against that release's API, and the template
fetches it by `version`. Give the same tag in both places: a template is not told the ref it was read
at, and a branch or a commit names no published program. `endpoint` is a GitHub service connection,
which Azure Pipelines reads a repository on GitHub through.

## Before the first run

**1. A service account for your CI system**, such as one for your Azure DevOps organisation, owned by the
team whose components it builds and given the **Maintainer** role.
[A service account](../README.md#a-service-account) says how; it is the same for every CI system.

**2. A variable group**, under **Pipelines → Library**, named as the pipeline links it (`lembos` above) and
open to the pipelines that publish:

| Variable                  | Value                                                           | Secret |
|---------------------------|-----------------------------------------------------------------|--------|
| `LEMBOS_CLIENT_ID`        | The account's client id                                         | no     |
| `LEMBOS_PRIVATE_KEY`      | The `.pem` base64-encoded on one line, as shown below           | yes    |
| `LEMBOS_IDENTITY_URL`     | The Identity Server, e.g. `https://identity.lembos.example.com` | no     |
| `LEMBOS_ORCHESTRATOR_URL` | The Orchestrator API, e.g. `https://api.lembos.example.com`     | no     |

A secret is typed on one line, which a `.pem` file is not; its base64 encoding is, and the program reads
either:

```shell
openssl base64 -A -in <client id>.pem
```

The template's parameters for these four default to the variables of the same names, so a pipeline that
links the group passes only what it built. A secret reaches a step only when the step names it, which the
template does; a pipeline that keeps them under other names passes them as parameters instead.

## Parameters

| Parameter         | Required | Description                                                                                 |
|-------------------|----------|---------------------------------------------------------------------------------------------|
| `version`         | yes      | The platform release the repository resource is pinned to, such as `v0.3.0`                 |
| `component`       | yes      | The component's qualified name as the Portal shows it, e.g. `ordering/order-api`, or its id |
| `repository`      | yes      | Where the build was pushed, without tag or digest                                           |
| `digest`          | yes      | The digest the push produced, `sha256:…` — the artifact's identity, so never a tag          |
| `tag`             | no       | The tag pushed with it; a label for people                                                  |
| `signatureRef`    | no       | Where the build's signature is, if the pipeline signed it                                   |
| `sbomRef`         | no       | Where the build's SBOM is, if the pipeline produced one                                     |
| `clientId`        | no       | The service account's client id; `$(LEMBOS_CLIENT_ID)` by default                           |
| `privateKey`      | no       | The private key, as the `.pem` or its base64 encoding; `$(LEMBOS_PRIVATE_KEY)` by default   |
| `identityUrl`     | no       | The Identity Server; `$(LEMBOS_IDENTITY_URL)` by default                                    |
| `orchestratorUrl` | no       | The Orchestrator API; `$(LEMBOS_ORCHESTRATOR_URL)` by default                               |
| `registryToken`   | no       | A token for pulling the program, for a registry that asks for one                           |
| `stepName`        | no       | The step's name, `lembos` by default; give each its own to publish several in one job       |

A parameter naming a variable the pipeline does not define, such as a group left unlinked, is reported as
missing rather than passed on as written.

Provenance is not a parameter. The template records `Build.Repository.Uri` as the source, without the
organisation name Azure Repos puts before the host, `Build.SourceVersion` as the commit,
`Build.SourceBranch` as the ref and the run's URL as the build.

## Outputs

The step sets output variables, read through its name:

| Variable             | Description                                                                  |
|----------------------|------------------------------------------------------------------------------|
| `LEMBOS_ARTIFACT_ID` | The platform's id for the artifact; the same on every run of the same digest |
| `LEMBOS_COORDINATE`  | `<repository>@<digest>`                                                      |

A later step in the job reads `$(lembos.LEMBOS_ARTIFACT_ID)`; a later job reads
`dependencies.<job>.outputs['lembos.LEMBOS_ARTIFACT_ID']`.

## What to expect

- **Re-runs are safe.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance. A retried job or a re-run stays green.
- **One component per digest.** If the same bytes are already registered to another component, the step
  fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.
- **Failures say why.** A refusal fails the step with the platform's own error text, both in the log and
  as an error on the run's summary. A missing permission, a group the account does not reach, an unknown
  component, a malformed digest and a key Identity has not confirmed each produce a different
  message.
- **Nothing to install.** The step downloads one self-contained program for the agent and checks it
  against the digest its release recorded. Linux and Windows agents are supported, x64 and ARM64, with
  `bash`, `curl` and `jq`, as Microsoft-hosted agents have; macOS agents are not.

The template runs the same program as the [GitHub Action](../GitHub/publish-artifact/README.md);
[Publishing from CI](../README.md) lists every wrapper.
