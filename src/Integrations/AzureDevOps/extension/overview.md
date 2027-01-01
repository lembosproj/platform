# Lembos Pipeline Tasks

Pipeline tasks for a [Lembos](https://lembos.dev) platform. Each runs the program of the platform release
the extension's version names, so install the version of the release you run.

| Task                           | What it does                                                       |
|--------------------------------|--------------------------------------------------------------------|
| `LembosPublishArtifact@1`      | Registers a pushed build as an artifact of the component it builds |
| `LembosRefreshDocumentation@1` | Reads again the documentation that a push changed                  |

## Publish an artifact

`LembosPublishArtifact` tells a [Lembos](https://lembos.dev) platform about a build your pipeline just pushed.
It registers the build as an **artifact** of the component it builds: identified by its content digest,
labelled by its tag, and with this run's repository, commit, branch and run recorded as its provenance. The
build then appears on the component's **Artifacts** tab in the Portal, where a release can pick it up.

```yaml
variables:
  - group: lembos

steps:
  - bash: |
      docker buildx build --push --metadata-file meta.json --tag acme.azurecr.io/apps/order-api:$(Build.BuildNumber) .
      echo "##vso[task.setvariable variable=IMAGE_DIGEST]$(jq -r '."containerimage.digest"' meta.json)"
    displayName: Build and push

  - task: LembosPublishArtifact@1
    name: lembos
    inputs:
      component: ordering/order-api
      repository: acme.azurecr.io/apps/order-api
      digest: $(IMAGE_DIGEST)
      tag: $(Build.BuildNumber)
```

Each version of this extension carries the platform release of the same number, and its tasks run the
program that release published, built against its API. A pipeline names only the task's major version,
`@1`, and runs the version installed in the organisation.

### Before the first run

**1. A service account for your CI system**, such as one for your Azure DevOps organisation, owned by the
team whose components it builds and given the **Maintainer** role.
[Publish from CI](https://lembos.dev/docs/use/ci) says how; it is the same for every CI system.

**2. A variable group**, under **Pipelines → Library**, named as the pipeline links it (`lembos` above) and
open to the pipelines that publish:

| Variable                  | Value                                                           | Secret |
|---------------------------|-----------------------------------------------------------------|--------|
| `LEMBOS_CLIENT_ID`        | The account's client id                                         | no     |
| `LEMBOS_PRIVATE_KEY`      | The `.pem` base64-encoded on one line, as shown below           | yes    |
| `LEMBOS_IDENTITY_URL`     | The Identity Server, e.g. `https://identity.lembos.example.com` | no     |
| `LEMBOS_ORCHESTRATOR_URL` | The Orchestrator API, e.g. `https://api.lembos.example.com`     | no     |

A secret is typed on one line, which a `.pem` file is not; its base64 encoding is, and the task reads
either:

```shell
openssl base64 -A -in <client id>.pem
```

The task's inputs for these four default to the variables of the same names, so a pipeline that links the
group passes only what it built.

### Inputs

| Input             | Required | Description                                                                                 |
|-------------------|----------|---------------------------------------------------------------------------------------------|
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

An input naming a variable the pipeline does not define, such as a group left unlinked, is reported as
missing rather than passed on as written.

Provenance is not an input. The task records `Build.Repository.Uri` as the source, without the
organisation name Azure Repos puts before the host, `Build.SourceVersion` as the commit,
`Build.SourceBranch` as the ref and the run's URL as the build.

### Outputs

| Variable     | Description                                                                  |
|--------------|------------------------------------------------------------------------------|
| `artifactId` | The platform's id for the artifact; the same on every run of the same digest |
| `coordinate` | `<repository>@<digest>`                                                      |

A later step in the job reads `$(lembos.artifactId)`, through the step's `name`; a later job reads
`dependencies.<job>.outputs['lembos.artifactId']`.

### What to expect

- **Re-runs are safe.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance. A retried job or a re-run stays green.
- **One component per digest.** If the same bytes are already registered to another component, the step
  fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.
- **Failures say why.** A refusal fails the step with the platform's own error text, both in the log and
  as an error on the run's summary.
- **Nothing to install on the agent.** The task downloads one self-contained program for the agent and
  checks it against the digest its release recorded. Linux and Windows agents are supported, x64 and ARM64;
  macOS agents are not. It needs no bash, .NET or other tools.

## Refresh documentation

`LembosRefreshDocumentation` tells the platform that a branch or tag was pushed. The platform reads again the
documentation kept in that repository at that ref, so a merge shows in the Docs tabs within minutes. Which entity reads
which folder is set on the entity in the Portal; the pipeline names none. It needs the same service account and variable
group as above.

```yaml
trigger:
  branches:
    include: [main]

variables:
  - group: lembos

steps:
  - task: LembosRefreshDocumentation@1
```

| Input          | Required | Description                                                          |
|----------------|----------|----------------------------------------------------------------------|
| `repository`   | no       | The Git repository that was pushed to; this run's own by default     |
| `ref`          | no       | The branch or tag that was pushed; this run's own by default         |
| `changedFiles` | no       | The files the push changed, one per line, from the repository's root |

It also takes `clientId`, `privateKey`, `identityUrl`, `orchestratorUrl` and `registryToken`, as above.

- **Without `changedFiles`, everything on the ref is read again.** Azure Pipelines does not say which commit was there
  before a push, so the task cannot work the files out. Give them, and only the documentation whose folder holds one
  is read; an empty list counts as not given.
- **Documentation set with Azure Repos' SSH address** (`git@ssh.dev.azure.com:v3/…`) needs that address as
  `repository`: it is not the HTTPS address written another way.
- **A push that touched no documentation succeeds** and reads nothing.
- **Each run tells only its own push.** Run it again when it fails, or press Read again in the Docs tab.
- **It reads for every team.** The account needs `catalog:documentation:refresh`, which **Maintainer** holds, and no
  reach over the entities' owners.

It sets no output variables.

## Where it is built

The tasks are built from
[`src/Integrations/AzureDevOps`](https://github.com/lembosproj/platform/tree/main/src/Integrations/AzureDevOps)
in the platform's repository, where issues and changes go. They run the same program as the GitHub Action
and the GitLab components; [Publish from CI](https://lembos.dev/docs/use/ci) lists them.
