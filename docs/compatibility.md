# Compatibility

What Lembos is tested with, what it is expected to work with, and where each version is pinned. **Tested with**
names a version something runs: the [toolchain workflow](../.github/workflows/toolchain.yml), the integration
suite, the quickstart in [lembosproj/deploy](https://github.com/lembosproj/deploy), or an install tested by hand, which
the table says. **Expected to work with**
is the range the platform is written against and the upstream project supports, untested outside the first column.
A pin that moves, moves this table in the same change; for Terraform, OpenTofu and Helm, a test fails until it does.

## The table

| Component       | Tested with                                                                                                                                                                                                                                                  | Expected to work with                                                           | Pinned in                                                                                                                                      |
|-----------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|---------------------------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------|
| Terraform       | **`1.16.7`** (the Worker's default), `1.9.5`, `1.17.0`                                                                                                                                                                                                       | 1.x from 1.9.5                                                                  | Worker `Tools:Toolchain:TerraformVersion`; `TestedToolchains`; the Northwind seed's other module blueprints pin `1.9.5`                        |
| OpenTofu        | **`1.13.9`** (the Worker's default), `1.11.14`                                                                                                                                                                                                               | 1.x from 1.11, the lines OpenTofu still fixes                                   | Worker `Tools:Toolchain:OpenTofuVersion`; `TestedToolchains`; the Northwind seed's `platform/redis-cache` pins `1.13.9`                        |
| Helm            | **`3.22.1`** (the Worker's default), `3.16.2`, `4.3.1`                                                                                                                                                                                                       | 3.16 and later, 4.x                                                             | Worker `Tools:Toolchain:HelmVersion`; `TestedToolchains`; the deploy walkthrough's `HelmVersion`; the Northwind seed's blueprints pin `3.16.2` |
| Kubernetes      | EKS in the quickstart's emulated AWS account, which Floci runs as k3s (`v1.34.1` when last checked); AKS `1.36` and `1.37` (an install tested by hand); 1.33's and 1.37's API schemas (the chart's CI renders every values file against them)                | 1.27 and later                                                                  | the chart's `Chart.yaml` `kubeVersion`; the site's Requirements                                                                                |
| PostgreSQL      | `17.6` (the chart's own and its CloudNativePG image; the platform's app host, so the integration suite); RDS `17` in the quickstart's emulated account (`17.12`), and Azure Database for PostgreSQL `17.11` (an install tested by hand), as external servers | 14 to 18, the majors PostgreSQL still supports                                  | the chart's `postgresql.simple.image.tag` and `postgresql.highAvailable.imageName`; both app hosts' `WithImageTag`                             |
| Redis           | `8.2` (the chart's own; the platform's app host); ElastiCache for Valkey `8` in the quickstart's emulated account (`8.1.12`), and Azure Managed Redis `7.4.3` (an install tested by hand), as external servers                                               | 7.4 and 8.x, and Valkey 8; high-available runs `8.8.0`, not yet run by anything | the chart's `redis.simple.image.tag` and `redis-ha.image.tag`; both app hosts' `WithImageTag`                                                  |
| Temporal server | `1.29` (the chart's simple mode; the platform's app host; the quickstart)                                                                                                                                                                                    | 1.29 to 1.32; high-available runs `1.32.2`, not yet run by anything             | the chart's `temporal.simple.image.tag` and `temporal-ha.server.image.tag`; the app host's `TemporalResource`                                  |
| Temporal UI     | `2.53.1` (the chart, every mode; the platform's app host)                                                                                                                                                                                                    | as tested                                                                       | the chart's `temporal.ui.image.tag`; the app host's `TemporalResource`                                                                         |
| CloudNativePG   | not run; CI renders its `Cluster` and `Database` against their schemas                                                                                                                                                                                       | 1.25 and later                                                                  | the chart's pre-render check and Prerequisites; the site's Requirements                                                                        |
| KEDA            | not run; CI renders the `ScaledObject` against its schema                                                                                                                                                                                                    | 2.17 and later                                                                  | the same                                                                                                                                       |
| Gateway API     | not run; CI renders the `HTTPRoute` and `BackendTLSPolicy` against their schemas                                                                                                                                                                             | 1.4 and later                                                                   | the same                                                                                                                                       |

## Why these

**Terraform, OpenTofu and Helm** are the one place the platform runs code it does not ship: the Worker fetches the
release a blueprint names, verifies it, and reads its exit codes, its JSON and — for a held state lock — its prose
(ADR012). A release that changes any of those breaks plans and applies, so each release named here is fetched and run
weekly through the executors' own command wrappers and parsers (the
[toolchain workflow](../.github/workflows/toolchain.yml) lists what it runs). Pull requests run the offline half, which
checks each release's archive against the checksums its project published and signed. The recordings live in the
Worker's tests (`Toolchain/Published`), and the online half fails if what is published stops matching them.

The defaults answer only for a blueprint version that names no tool version; one that names a version gets that
version. Each is the newest patch of a line its project still fixes: Terraform's 1.16, a minor behind the newest,
whose first patches have not landed; OpenTofu's 1.13; and Helm's 3.22, its last 3.x line. A Helm release supports
the Kubernetes minor it was built against and the three below it, so 3.22 covers 1.34 to 1.37. Helm 3's security
fixes end on 10 February 2027.

**Helm 4 applies as Helm 3 does.** By default Helm 4 applies server-side, which fails an upgrade, and its
rollback, over a field another manager owns — a replica count an autoscaler or `kubectl scale` set. The executor has
it apply client-side instead (ADR012). Run by hand against a cluster with 3.16.2, 3.22.1 and 4.3.1, the executor's
whole sequence — install, an upgrade over a field `kubectl scale` set, a failed upgrade rolled back over it, an
interrupted one left pending and recovered by rollback — ends the same way under each; the weekly workflow checks
that every tested release still knows each flag the executor passes. The default stays on Helm 3 until moving every
blueprint without a pin to 4 is decided on its own: how `--wait` decides a rollout is ready changed with it.

The range for Terraform is the 1.x line from 1.9.5, the oldest tested, because the JSON the executor reads is
covered by Terraform 1.x's compatibility promises while its lock report is not, and a state written by a newer
Terraform cannot be read by an older one, so a blueprint's pin can only move forward (ADR012). State kept in Azure narrows
it to 1.11 and later, in Terraform and OpenTofu alike: only from 1.11 does the `azurerm` backend take a secret by its
file and turn the Azure CLI off, and a run pinning an earlier release with state there is refused before it starts.

**OpenTofu** runs the same modules against the same state, so the range is the lines OpenTofu still fixes — the
newest three, 1.11 to 1.13 — and a blueprint moves between the two tools without its state moving. The same door
applies within each: a state written by a newer OpenTofu, or by a Terraform newer than the one OpenTofu forked from,
is not read by an older one. **Their licences differ**: Terraform from 1.6 is under the Business Source License 1.1,
and OpenTofu under the Mozilla Public License 2.0. The platform ships neither; the Worker fetches the one a blueprint
names from its publisher.

**The dependencies** are the chart's, and the platform's app host runs the chart's PostgreSQL and Redis, so the
integration suite proves what ships. The quickstart installs into an emulated AWS account, as an AWS install is, so
its PostgreSQL and Redis are external servers: RDS and ElastiCache for Valkey, as Floci emulates them. The install
on AKS, tested by hand, ran Azure's managed PostgreSQL and Redis the same way. Redis 7.4 works because Lembos uses
nothing Redis 8 added. The
high-available modes run what their upstream charts are released with — `redis-ha` 4.39.0, Temporal's chart
1.8.0 — named as values so a dependency bump cannot move them unseen; nothing runs them yet. Temporal's simple
mode stays on 1.29 because Temporal stopped publishing the `auto-setup` image it uses after that line.

## What the platform builds against

| Component                       | Version                                                        | Pinned in                                                                  |
|---------------------------------|----------------------------------------------------------------|----------------------------------------------------------------------------|
| .NET SDK                        | `10.0.404`, rolling forward                                    | `global.json`                                                              |
| ASP.NET Core, EF Core           | `10.0.15`                                                      | `Directory.Packages.props`                                                 |
| Aspire                          | `17.0.0`; its Npgsql EF Core client `17.0.0-preview.1.26567.5` | `Directory.Packages.props`; DCP and the dashboard come from the Aspire CLI |
| Temporal .NET SDK               | `1.21.0`                                                       | `Directory.Packages.props`                                                 |
| Hot Chocolate, Strawberry Shake | `16.7.3`                                                       | `Directory.Packages.props`                                                 |
| OpenIddict                      | `7.7.2`                                                        | `Directory.Packages.props`                                                 |
| OpenTelemetry                   | `1.20.1`                                                       | `Directory.Packages.props`                                                 |
| Base images                     | `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra`    | each service's `Dockerfile`                                                |

**One prerelease package ships: Aspire's Npgsql EF Core client.** Aspire 17.0.0 has published it only as a preview
so far, and the rest of Aspire moved to 17 with it; it goes back to `$(AspireVersion)` once a stable 17 is out. The
app host takes its DCP and dashboard from the installed Aspire CLI; where none is installed, as in CI, the build runs
the CLI paired with `Aspire.Hosting.AppHost` through `dnx`.

## Moving a pin

1. For Terraform, OpenTofu or Helm, add the release to `TestedToolchains` in the Worker's tests and record what its
   project published under `Toolchain/Published`: Terraform's `terraform_<version>_SHA256SUMS` and its `.sig`, as
   HashiCorp serves them; OpenTofu's `tofu_<version>_SHA256SUMS` and its `.gpgsig`, from the release on GitHub;
   Helm's `.sha256sum` for each platform in `TestedToolchains.Platforms`, one line each, in
   `helm-v<version>_SHA256SUMS`.
2. Run the toolchain workflow by hand, or locally:
   `LEMBOS_TOOLCHAIN_ONLINE=1 dotnet test --project tests/Worker/Lembos.Platform.Worker.Tests --filter "TestCategory=Toolchain"`.
3. Move the default, if that is the change, in `ToolchainConfig` — or an image tag in the chart and the app
   hosts — and this table, which the Worker's tests read.
