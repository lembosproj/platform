# Getting started

Lembos is built with **.NET 10** and runs locally under Aspire. This page is the long form of the README's
quick start: what to install, how the platform is reached once it runs, and what it seeds.

## Prerequisites

- Clone the repository:
  ```shell
  git clone https://github.com/lembosproj/platform
  ```
- Install and start [Docker](https://docs.docker.com/engine/install/)
- Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download)
- Install the [Aspire CLI](https://aspire.dev/get-started/install-cli/)
- Optionally, [Visual Studio Code](https://code.visualstudio.com/docs/getstarted/overview#_install-vs-code) with the
  [Docker Extension Pack](https://marketplace.visualstudio.com/items?itemName=ms-azuretools.vscode-docker), the
  [C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit) and the
  [Aspire extension](https://marketplace.visualstudio.com/items?itemName=microsoft-aspire.aspire-vscode), or any .NET IDE

### Windows

On Windows, the following PowerShell, run as **Administrator**, installs the tools above through a
[WinGet configuration](../.config/configuration.vscode.winget): WSL with Ubuntu, Docker Desktop, the .NET 10
SDK, the Aspire CLI, Visual Studio Code and its extensions.

```powershell
Install-Module -Name Microsoft.WinGet.Configuration -AllowPrerelease -AcceptLicense  -Force
$Env:Path = [System.Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [System.Environment]::GetEnvironmentVariable("Path","User")
Get-WinGetConfiguration -file .\.config\configuration.vscode.winget | Invoke-WinGetConfiguration -AcceptConfigurationAgreements
```

> [!NOTE]
> After running the script, restart your machine.

### Dev container

[`.devcontainer`](../.devcontainer/devcontainer.json) opens the repository in a container with the SDK, the
Aspire CLI and Docker from the host. It forwards the gateway's two ports and the Aspire dashboard, and trusts
the development certificate the way CI does, so `aspire start` and the test suite work unchanged inside it.

## Running the solution

> [!WARNING]
> Docker must be running before you start the solution.

```shell
# Trust the development certificate. Once per machine, and the whole of the TLS setup
aspire certs trust

# Start everything: dependencies and the platform services
# starts in detached mode, use `aspire run` for attached mode
aspire start

# to stop running instance
aspire stop

# Test everything: integration and unit tests
dotnet test --solution Lembos.slnx
```

Each service applies its own migrations at startup, so the first run creates both schemas. The Orchestrator's
surface is GraphQL: the public schema at `/graphql`, and the platform's own at `/internal/graphql`, served only to its
machines on port 8431, which the gateway does not publish (ADR009). Both schemas are committed in
[`src/Orchestrator/Lembos.Orchestrator.GraphQL.Client`](../src/Orchestrator/Lembos.Orchestrator.GraphQL.Client), and
the public one is copied to [`contracts/orchestrator.schema.graphql`](../contracts/orchestrator.schema.graphql).
`./scripts/export-schema.sh` regenerates all three after an operation changes, and CI checks them.

Before it declares anything, the app host generates every development secret it needs — client secrets,
signing keys, certificates, database passwords — into its user secrets, keeping whatever is already there.
Nothing to run; [Configuring the platform](./platform-configuration.md#development-secrets) says what is made
and how to supply your own.

## How you reach it

Everything a browser talks to is published behind a gateway, one hostname per service:

| Address                                   | What answers                                    |
|-------------------------------------------|-------------------------------------------------|
| `https://portal.dev.localhost:8433`       | The Portal                                      |
| `https://identity.dev.localhost:8433`     | The Identity Server — also the OIDC issuer      |
| `https://orchestrator.dev.localhost:8433` | The Orchestrator's `/graphql`                   |
| `https://mcp.dev.localhost:8433`          | The MCP server's `/mcp`, for an AI tool         |
| `https://localhost:8433`                  | The gateway itself, which lists the ones above  |

Beside them, the development tools with a page of their own: MailPit at `https://mail.dev.localhost:8433`, where
every invitation and notification email lands; webhook-tester at `https://webhooks.dev.localhost:8433`, where every
request a webhook is sent lands with its headers and signature; Floci's console at `https://floci.dev.localhost:8433`;
and Temporal's web UI at `https://temporal.dev.localhost:8433`, which signs Administrators in through Identity.

There is no hosts file to edit and no other certificate to install. Every `*.localhost` name resolves to the
loopback address, and the ASP.NET Core development certificate covers `*.dev.localhost`. That is why the zone is
`dev.localhost`, and why a name one label deeper, like `portal.lembos.dev.localhost`, is refused at startup: the
certificate would not cover it.

The services serve plain HTTP on addresses the app host allocates on every run. The gateway,
[`Lembos.AppHost.Proxy`](../src/AppHost/Lembos.AppHost.Proxy) (a YARP host), reaches them through service discovery.
This matters because an OIDC issuer, a redirect URI and a CORS origin must be the same string in the browser and in
four servers. Behind the gateway they are constants, declared in
[`PlatformConfig`](../src/AppHost/Lembos.AppHost/Platform/PlatformConfig.cs), and the Helm chart produces the same
ones for its ingress.

- **`8080` and `8433` are the only ports this repository writes down.** If something else holds them, change
  `platform:gateway:httpPort` / `httpsPort`. The integration suite picks two free ports of its own, so
  `aspire start` and `dotnet test` can run side by side.
- **Claude Code needs the development certificate.** It does not trust the one your browser does. Save its public half,
  and set `NODE_EXTRA_CA_CERTS` to that file where Claude Code starts:
  `openssl s_client -connect localhost:8433 -servername mcp.dev.localhost </dev/null | openssl x509 > lembos-dev.pem`.
- **Reach Identity by its hostname.** OpenIddict refuses `/connect` requests that did not arrive over HTTPS.
  Setting `platform:gateway:enabled` to `false` gives every service its own HTTPS endpoint instead.

## Sample data

In Development the Orchestrator also seeds **Northwind Retail Group**, an invented retailer, so the Portal has
something to show and the integration tests have a catalog they did not have to build:

- two business areas holding three capabilities, three software systems, five components, three APIs and two
  resources, each component and resource with a spec and each component with an artifact;
- eight blueprints whose published versions pin packages in the Northwind registry: a landing zone, a database and a
  cache for each cloud, and two charts for any cluster;
- two execution targets, production and non-production, in the cloud `platform:sampleData:cloud` names: AWS accounts in
  the AWS emulator, signed in to as a role the app host makes there each time it starts, or subscriptions in the Azure
  emulator (Floci-Az, `https://floci-az-lembos.dev.localhost:4577`), signed in to as its development app;
- two environments — a sandbox, and a production with two regions — on that cloud's landing zone, with their slots
  waiting to be built;
- six groups and five people who own it all.

The app host runs only the emulator of the cloud the sample is built in. `aws` is the default; start with
`platform__sampleData__cloud=azure` in the environment, or set `platform:sampleData:cloud` in user secrets, to build it on
Azure ([Sample data](platform-configuration.md#sample-data)). The five people's invitations go to a domain that
receives no mail; [Trying the sample with real people](platform-configuration.md#trying-the-sample-with-real-people) says
which mailboxes to create and how to send the mail, so people can sign in as them.

Only the emulators' credentials are seeded, because their secrets are public. No placement rule, policy or release is
seeded; make those in the Portal. Under the app host the root group also has a webhook to its own webhook-tester
session, which receives every event under it. Elsewhere `SampleData:WebhookTesterUrl` is unset and no webhook is
seeded.

Two things behave differently from a real installation. The AWS emulator answers with one fixed account, so a
target's check skips the account comparison there: an emulated target can be Reachable while it names the wrong
account. And the checks of one blueprint's versions all record on that blueprint, so checks that run at the same time
conflict. Temporal retries them, so a fresh seed shows about one failed attempt.

The sample is written through the aggregates rather than inserted as rows, so it has a full audit trail, and it is
seeded once: a later start recognises it and does nothing. The declaration is
[`Northwind.cs`](../src/Orchestrator/Lembos.Orchestrator.Infrastructure/Persistence/Seeding/Northwind.cs); add to it there
rather than in the seeder beside it.

Off everywhere else, and deliberately: a deployment that says nothing gets an empty catalog, because an
installation that acquired invented teams and invented production systems by accident is worse than one with
no catalog at all. To turn it on elsewhere:

```shell
SampleData__Enabled=true
```
