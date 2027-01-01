# Lembos CI components for GitLab

GitLab CI/CD components that run a [Lembos](https://lembos.dev) platform command from your pipeline. Each adds one job.

| Component                                         | What it does                                                       |
|---------------------------------------------------|--------------------------------------------------------------------|
| [`publish-artifact`](#publish-artifact)           | Registers a pushed build as an artifact of the component it builds |
| [`refresh-documentation`](#refresh-documentation) | Reads again the documentation that a push changed                  |

Use the version of the platform release you run: `@1.4.2` for a platform on 1.4.2. Each version of these
components carries the platform release of the same number, and runs the program that release published,
built against its API. `@1` follows the newest 1.x version, which suits a platform that is kept up to date.
A branch or a commit names no published program, so the job refuses one.

On a GitLab instance of your own, mirror this project into it and include the components from there: an
instance includes components only from its own projects.

## Before the first run

**1. A service account for your CI system**, such as one for your GitLab group, owned by the team whose
components it builds and given the **Maintainer** role. [Publish from CI](https://lembos.dev/docs/use/ci)
says how; it is the same for every CI system.

**2. Four CI/CD variables**, under **Settings → CI/CD → Variables** of the group that holds the projects
that publish. Every project in the group inherits them, so none configures anything of its own.

| Variable                  | Value                                                           | Visibility        |
|---------------------------|-----------------------------------------------------------------|-------------------|
| `LEMBOS_CLIENT_ID`        | The account's client id                                         | Masked            |
| `LEMBOS_PRIVATE_KEY`      | The `.pem` base64-encoded on one line, as shown below           | Masked and hidden |
| `LEMBOS_IDENTITY_URL`     | The Identity Server, e.g. `https://identity.lembos.example.com` | Visible           |
| `LEMBOS_ORCHESTRATOR_URL` | The Orchestrator API, e.g. `https://api.lembos.example.com`     | Visible           |

GitLab masks only a value on one line without spaces, which a `.pem` file is not; its base64 encoding is,
and the program reads either:

```shell
openssl base64 -A -in <client id>.pem
```

They are variables rather than inputs because an input is written into the pipeline's configuration, which
anyone who can see the pipeline can read. Mark them **Protected** and only pipelines on protected branches
and tags can publish.

## publish-artifact

Tells the platform about a build your pipeline just pushed. The job registers the build as an **artifact** of
the component it builds: identified by its content digest, labelled by its tag, and with this pipeline's
project, commit, ref and pipeline recorded as its provenance. The build then appears on the component's
**Artifacts** tab in the Portal, where a release can pick it up.

```yaml
include:
  - component: gitlab.com/lembosproj/ci/publish-artifact@1.0.0
    inputs:
      needs: [build]
      component: ordering/order-api
      repository: $CI_REGISTRY_IMAGE/order-api
      digest: $IMAGE_DIGEST
      tag: $CI_COMMIT_SHORT_SHA

build:
  stage: build
  script:
    - docker buildx build --push --metadata-file meta.json --tag "$CI_REGISTRY_IMAGE/order-api:$CI_COMMIT_SHORT_SHA" .
    - echo "IMAGE_DIGEST=$(jq -r '."containerimage.digest"' meta.json)" > build.env
  artifacts:
    reports:
      dotenv: build.env
```

The job waits for the jobs in `needs` and takes the digest from their dotenv report, which is how GitLab
passes a value from one job to the next.

### Inputs

| Input           | Required | Description                                                                                 |
|-----------------|----------|---------------------------------------------------------------------------------------------|
| `needs`         | yes      | The job that pushed the build, whose dotenv report carries the digest                       |
| `component`     | yes      | The component's qualified name as the Portal shows it, e.g. `ordering/order-api`, or its id |
| `repository`    | yes      | Where the build was pushed, without tag or digest                                           |
| `digest`        | yes      | The digest the push produced, `sha256:…` — the artifact's identity, so never a tag          |
| `tag`           | no       | The tag pushed with it; a label for people                                                  |
| `signature-ref` | no       | Where the build's signature is, if the pipeline signed it                                   |
| `sbom-ref`      | no       | Where the build's SBOM is, if the pipeline produced one                                     |
| `stage`         | no       | The stage the job runs in, the pushing job's or any after it; `build` by default            |
| `job-name`      | no       | The job's name, `publish-artifact` by default; give each its own to publish several         |
| `image`         | no       | The image the job runs in; see [What to expect](#what-to-expect)                            |

An input's value may name a variable, such as `$IMAGE_DIGEST`; the runner fills it in when the job starts.
Anything else a job takes, such as `rules`, `tags` or a `timeout`, is added by naming the job again in your
`.gitlab-ci.yml`; GitLab merges the two.

Provenance is not an input. The component records `CI_PROJECT_URL` as the source, `CI_COMMIT_SHA` as the
commit, `CI_COMMIT_REF_NAME` as the ref and `CI_PIPELINE_URL` as the build.

### Outputs

The job leaves a dotenv report, so a later job that `needs` it has these as variables:

| Variable             | Description                                                                  |
|----------------------|------------------------------------------------------------------------------|
| `LEMBOS_ARTIFACT_ID` | The platform's id for the artifact; the same on every run of the same digest |
| `LEMBOS_COORDINATE`  | `<repository>@<digest>`                                                      |

- **Re-runs are safe.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance. A retried job or a re-run pipeline stays green.
- **One component per digest.** If the same bytes are already registered to another component, the job
  fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.

## refresh-documentation

Tells the platform that a branch or tag was pushed and which files changed. The platform reads again the documentation
kept in those files' folders, so a merge shows in the Docs tabs within minutes. Which entity reads which folder is set
on the entity in the Portal; the pipeline names none.

```yaml
include:
  - component: gitlab.com/lembosproj/ci/refresh-documentation@1

refresh-documentation:
  rules:
    - if: $CI_PIPELINE_SOURCE == "push" && $CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH
```

| Input           | Required | Description                                                                                      |
|-----------------|----------|--------------------------------------------------------------------------------------------------|
| `repository`    | no       | The Git repository that was pushed to; this project's own by default                             |
| `ref`           | no       | The branch or tag that was pushed; this pipeline's own by default. Another needs `changed-files` |
| `changed-files` | no       | The files the push changed, one per line, from the repository's root; compared by default        |
| `stage`         | no       | The stage the job runs in; `build` by default. It waits for no other job                         |
| `job-name`      | no       | The job's name, `refresh-documentation` by default                                               |
| `image`         | no       | The image the job runs in; see [What to expect](#what-to-expect)                                 |

- **The job works out the files** by comparing the commit before the push with the one after, in its checkout. GitLab
  fetches the last 20 commits unless the project says otherwise; set `GIT_DEPTH: 0` on the job where pushes are longer.
  When it cannot compare them, as on a first push or a force push, it says why, and everything read from this
  repository at this ref is read again.
- **A push that touched no documentation succeeds** and reads nothing.
- **Each run tells only its own push.** GitLab cancels a pipeline for a newer push by default; `workflow: auto_cancel:
  on_new_commit: none` keeps it. Run the job again when it fails, or press Read again in the Docs tab.
- **It reads for every team.** The account needs `catalog:documentation:refresh`, which **Maintainer** holds, and no
  reach over the entities' owners.

It sets no outputs.

## What to expect

- **Failures say why.** A refusal fails the job with the platform's own error text in its log. A missing
  permission, a group the account does not reach, an unknown component, a malformed digest and a
  key Identity has not confirmed each produce a different message.
- **Linux runners.** The job runs in `image` on a Linux runner, x64 or ARM64. The default,
  `mcr.microsoft.com/dotnet/runtime-deps:10.0`, has what the program needs and gets `curl` and `jq` from
  `apt-get` on each run, and `git` for `refresh-documentation`; an image of your own with glibc, `bash`, `curl`, `jq`
  and `git` skips that. The program is downloaded for the runner and checked against the digest its release recorded,
  so the job needs no .NET. `publish-artifact` does not clone the repository.
- **A registry that asks for a token** to pull the program gets the one in the CI/CD variable
  `LEMBOS_REGISTRY_TOKEN`, when the group or project sets it.

The components are built from
[`src/Integrations/GitLab`](https://github.com/lembosproj/platform/tree/main/src/Integrations/GitLab) in the
platform's repository, where issues and changes go; each platform release publishes them here. They run the
same program as the GitHub Action and the Azure Pipelines tasks; [Publish from CI](https://lembos.dev/docs/use/ci)
lists them.
