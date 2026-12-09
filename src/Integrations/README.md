# Publishing from CI

A team's pipeline tells a Lembos platform about each build it pushes, right after the push. The build is
registered as an **artifact** of the component it builds: identified by its content digest, labelled by its
tag, and with the pipeline's repository, commit, ref and run recorded as its provenance. It then appears on
the component's **Artifacts** tab in the Portal, where a release can pick it up.

One program does the work, and each CI system gets a thin wrapper that runs it, published to that system's own
marketplace by each platform release:

| CI system       | Wrapper                                                    | Published as                                                                          |
|-----------------|------------------------------------------------------------|---------------------------------------------------------------------------------------|
| GitHub Actions  | [GitHub/lembos-action](GitHub/lembos-action/README.md)     | `lembosproj/lembos-action@vX.Y.Z`, `command: publish-artifact`, in GitHub Marketplace |
| GitLab CI/CD    | [GitLab](GitLab/README.md), a CI/CD component              | `gitlab.com/lembosproj/ci/publish-artifact@X.Y.Z`, in the catalog                     |
| Azure Pipelines | [AzureDevOps/extension](AzureDevOps/extension/overview.md) | `LembosPublishArtifact@1`, in the Visual Studio Marketplace                           |

Each package carries the platform's version as its own. Each release publishes the program its wrappers run,
built against that release's API, and a wrapper fetches the program of the release its version names; a branch
or a commit names no published program.

GitHub Marketplace lists one action per repository, so the GitHub Action is one action for every command,
chosen by its `command` input; GitLab and Azure Pipelines can hold many steps in one project or extension,
so there each command is a component or a task of its own. The single-command
[GitHub/publish-artifact](GitHub/publish-artifact/README.md) still works from this repository at a release
tag, and Azure Pipelines has a [steps template](AzureDevOps/README.md) for organisations that do not install
extensions.

## A service account

A pipeline signs in as a service account, never as a person. Every wrapper needs one, set up the same way.
An Administrator creates it under **Organization → Service accounts**. Create one per CI system, such as one
for your GitHub organisation or your GitLab group, rather than one per repository. Then:

- **Owner.** Choose the team that owns the components the pipeline builds, or a group above all of them.
  Owning gives the account reach over that group's subtree, and publishing needs reach over the
  component's owner.
- **Role.** Assign **Maintainer**. A custom role works too if it holds `infrastructure:artifacts:write`,
  `infrastructure:artifacts:read` (the program reads back what it registered) and `catalog:components:read`
  (needed when the component is given by name rather than id).
- **Private key.** Creating the account downloads `<client id>.pem` once. Lembos keeps only the public
  half, so this file is the only copy. An account given a public key you generated yourself takes that
  pair's private key instead: RSA, or ECDSA on P-256, P-384 or P-521.

The program takes the key as the whole `.pem` file, or as that file base64-encoded on one line. GitLab
masks only a value on one line, and an Azure Pipelines secret is typed on one, so there the key is stored
encoded:

```shell
openssl base64 -A -in <client id>.pem
```

The account's page in the Portal shows when Identity has confirmed its key, usually within seconds. A run
started before that is refused with `invalid_client`.

## What every wrapper does

- **Fetches the program and checks it.** `fetch-ci.sh` downloads the one self-contained file built for the
  runner, from the release's OCI artifact `ghcr.io/lembosproj/platform/ci:<version>`, and checks it against
  the digest the release recorded. The job needs no .NET; Linux and Windows runners are supported, x64 and
  ARM64, and macOS runners are not.
- **Records provenance from the pipeline.** The repository, commit, ref and run come from the CI system's
  own variables, never from an input.
- **Is safe to re-run.** Publishing a digest the component already has returns the artifact registered the
  first time, with that first run's provenance.
- **Keeps one component per digest.** If the same bytes are already registered to another component, the
  step fails and names that component. To ship one build as several components, push it to a repository of
  each one's own; one push to several repositories keeps the digest identical.
- **Fails with the platform's words.** A refusal fails the step with the platform's own error text, in the
  log and, where the CI system has them, as an error on the run's summary.

## Another CI system

The program is `Lembos.Integrations.Ci`, and a wrapper for another CI system is a file beside these. It runs
`fetch-ci.sh`, which writes `path=<file>`, and runs that file as `<file> <command>`, such as
`<file> publish-artifact`, with:

- **Inputs** as environment variables named `LEMBOS_<INPUT>`: the GitHub Action's input names upper-cased
  with dashes as underscores, such as `LEMBOS_CLIENT_ID` and `LEMBOS_SIGNATURE_REF`.
- **Provenance** as `LEMBOS_SOURCE_REPOSITORY`, `LEMBOS_SOURCE_COMMIT`, `LEMBOS_SOURCE_REF` and
  `LEMBOS_BUILD_REF`.
- **Outputs** written to the file `LEMBOS_OUTPUT` names, one `name=value` line each: `artifact-id` and
  `coordinate`.

`fetch-ci.sh` reads `LEMBOS_CI_VERSION`, the release tag, and `LEMBOS_CI_OS` and `LEMBOS_CI_ARCH`, the
runner's platform, which fall back to GitHub's variables and then to `uname`. Its comment lists the rest.

## Publishing to the marketplaces

`build-marketplace-packages.sh <X.Y.Z> <directory>` writes the three packages for a release: `github` is the
whole content of the `lembosproj/lembos-action` repository, `gitlab` the whole content of the component
project, and `azure-devops` the extension for `tfx extension create`. Pull request validation builds them at
0.0.0, checks each against its CI system's schema and packages the extension (`pr-validation.yml`,
`marketplaces`); the tests in `tests/Integrations` hold each package's inputs to the program's and run the
Azure Pipelines task under Node.

The release publishes them for every finished release once the repository variable `PUBLISH_TO_MARKETPLACES`
is `true` (`release.yml`, `marketplace-*`). A release candidate is never published: a marketplace keeps every
version it is given, and Azure DevOps takes only numbers. The workflow reads:

| Setting                                                       | For                                                   |
|---------------------------------------------------------------|-------------------------------------------------------|
| `vars.LEMBOS_APP_CLIENT_ID`, `secrets.LEMBOS_APP_PRIVATE_KEY` | The Lembos CI app, to push to the action's repository |
| `secrets.GITLAB_COMPONENT_TOKEN`                              | A project access token of the component project       |
| `vars.GITLAB_COMPONENT_PROJECT`                               | The component project, `lembosproj/ci` if unset       |
| `vars.AZURE_MARKETPLACE_PUBLISHER`                            | The Marketplace publisher id, `lembos` if unset       |
| `vars.AZURE_MARKETPLACE_CLIENT_ID`, `…_TENANT_ID`             | The Entra app that signs in to the Marketplace        |
