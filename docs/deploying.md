# Deploying

Each deployable project has its own `Dockerfile`, on Microsoft's chiseled .NET images, and the whole of what
a Kubernetes installation pulls is published by the `Release` workflow:

| Package                                                                             | What                                                        |
|-------------------------------------------------------------------------------------|-------------------------------------------------------------|
| `ghcr.io/lembosproj/platform/{identity,orchestrator,portal,worker,setup}:<version>` | The five images, for `linux/amd64` and `linux/arm64`        |
| `ghcr.io/lembosproj/platform/values-schema:<version>`                               | The platform contract, as an OCI artifact                   |
| `ghcr.io/lembosproj/platform/ci:<version>`                                          | The program CI pipelines run, one file per runner platform  |

Every one carries a provenance attestation and, for the images, an SBOM, and every one is signed with the
workflow's own identity through cosign, so a chart can refuse an artifact that was not built here.

## How a release is cut

Nobody pushes a tag. Every push to `main` is a candidate — validated as a pull request before it merged,
not again on `main` — and [semantic release](../release.config.mjs) decides from the conventional commit prefixes since the last tag
whether there is a release and what number it gets: `feat` is a minor, `fix` and `perf` a patch,
`BREAKING CHANGE` a major, and a `main` with none of those since the last tag releases nothing.

Until `1.0.0` has passed its install test, `main` releases candidates: `1.0.0-rc.1`, then `1.0.0-rc.2` for
each fix, marked as pre-releases on GitHub and never tagged `latest`. semantic-release needs one ordinary
release branch beside a pre-release channel, so a `release` branch stands at the first commit meanwhile and
never moves. Once the test passes, the configuration names `main` alone and the `release` branch is deleted;
the next push releases `1.0.0` from what the candidates tested.

The workflow publishes in the order a consumer needs: the images and the schema artifact first, tagged with
the version, then the tag and the GitHub release with the generated notes and the schema file as an asset.
A release therefore never names an image that is not there, which is what the chart's own release relies on.

Releases run one at a time. When `main` moves while one is building, that run publishes nothing, and the run for
the newer commit, queued behind it, releases the version instead.

```shell
./scripts/build-images.sh --tag dev           # the same images, locally, for a kind or k3s cluster
```

## Public packages

What this repository publishes is public, whatever the repository itself is. The Helm chart in
[lembosproj/deploy](https://github.com/lembosproj/deploy) and the CI wrappers pull the packages anonymously.
Visibility is a property of each GHCR package, set once in its settings after the first release publishes it — the
workflow cannot set it — and a package left private fails the chart's release with "not published, or not public".
This is also why the contract is an OCI artifact rather than a file in the repository.

## What the chart takes from here

- **The settings in `PlatformConfig`**, through the published contract. The chart's `values.schema.json`
  carries a copy of it, its workflow compares the copy with the artifact of the release its `appVersion`
  names, and its release refuses a platform that published none.
  [Configuring the platform](./platform-configuration.md#the-contract-and-the-chart) has the mechanics.
- **The Secrets the app host asks the setup tool for** (`LocalSetupSpec`), which are the ones the chart's
  setup job asks for. Nothing compares these two: a secret added to one is added to the other by hand.

The chart is versioned apart: its `appVersion` names the platform release it installs, and bumping it is
the moment the chart takes a new contract.
