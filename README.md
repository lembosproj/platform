# Lembos – Internal Developer Platform

[![Release](https://github.com/lembosproj/platform/actions/workflows/release.yml/badge.svg?branch=main)](https://github.com/lembosproj/platform/actions/workflows/release.yml)
[![Toolchain](https://github.com/lembosproj/platform/actions/workflows/toolchain.yml/badge.svg?branch=main)](https://github.com/lembosproj/platform/actions/workflows/toolchain.yml)
[![CodeQL](https://github.com/lembosproj/platform/actions/workflows/github-code-scanning/codeql/badge.svg?branch=main)](https://github.com/lembosproj/platform/actions/workflows/github-code-scanning/codeql)

## What is Lembos?
Lembos is an **[Internal Developer Platform (IDP)](https://internaldeveloperplatform.org)**.
It gives developers standard, self-service workflows for building, deploying and running software, so they do not
have to learn every system underneath.

Lembos is not just a developer portal, and not only a catalog of services. It is the system that
controls how software is deployed, configured, and governed.

For what it does, feature by feature — each one mapped to the Module that carries it and the decision
that shaped it — read  
👉 **[What Lembos Does](./docs/features.md)**

For technical decisions and system design, see:

- **[Architecture Decision Records (ADRs)](./docs/architecture-decisions)** — why the architecture is the way it
  is: one document per decision in force, with its reasons and consequences.
- **[Domain model documentation](./docs/domain)** — what the model is: each Module's entities, their lifecycle, and
  the events they raise. It changes with the code.

Start with the domain docs for "how does this work"; reach for an ADR when the question is "why was it built this way".

---

## Getting started

Lembos is built with **.NET 10**. With Docker running and the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download)
and the [Aspire CLI](https://aspire.dev/get-started/install-cli/) installed:

```shell
git clone https://github.com/lembosproj/platform && cd platform
aspire certs trust      # once per machine: the whole of the TLS setup
aspire start            # dependencies and the platform services; `aspire stop` ends it
```

Then open `https://portal.dev.localhost:8433`. Everything else — the full prerequisites, the Windows and
dev-container setups, how each service is reached, the sample data — is in
[Getting started](./docs/getting-started.md).

| Page                                                         | Covers                                                                           |
|--------------------------------------------------------------|----------------------------------------------------------------------------------|
| [Getting started](./docs/getting-started.md)                 | Prerequisites, running the solution, the gateway and hostnames, sample data      |
| [Configuring the platform](./docs/platform-configuration.md) | `PlatformConfig`, the exported contract, development secrets, GitHub onboarding  |
| [Deploying](./docs/deploying.md)                             | Images, releases, and what the Helm chart takes from this repository             |
| [What Lembos does](./docs/features.md)                       | Every feature, mapped to the Module that carries it                              |
| [Compatibility](./docs/compatibility.md)                     | What Lembos is tested with, what it should work with, and where each is pinned   |

## Project layout

| Project                                | What it is                                                                                                                      |
|----------------------------------------|---------------------------------------------------------------------------------------------------------------------------------|
| `Lembos.Core`                          | Framework-free primitives every service shares — the closed `Permission` set, the built-in roles, service accounts and users    |
| `Lembos.Orchestrator.Domain`           | Aggregates, value objects, and invariants. No dependencies on anything above it                                                 |
| `Lembos.Orchestrator.Application`      | Commands, queries and read models, each beside the handler that executes it — plus the pipeline, validators and policy subjects |
| `Lembos.Orchestrator.Infrastructure`   | EF Core model, repositories, read stores                                                                                        |
| `Lembos.Orchestrator.GraphQL`          | The schema: one field per operation, organised by Module the way the layers below it are                                        |
| `Lembos.Orchestrator.Api`              | The host: configuration, auth, and `/graphql`                                                                                   |
| `Lembos.Orchestrator.GraphQL.Client`   | Generated from the published schema, and referencing no server assembly. What consumers use                                     |
| `Lembos.Identity.Server`               | Accounts, credentials, and the tokens the platform trusts                                                                       |
| `Lembos.Identity.Client`               | How every caller gets a token: the signed client assertion, each grant, and a service account's token renewed before it lapses  |
| `Lembos.Portal.WebApp`                 | How a person uses the platform                                                                                                  |
| `Lembos.Portal.Components`             | The Portal's pages, one folder per area: Workspace, Platform, Organization, Notifications, Overview                             |
| `Lembos.Components`                    | The chrome both browser apps share: layout, theme, the four request states                                                      |
| `Lembos.ServiceDefaults`               | Telemetry, health, discovery, resilience — taken by every service                                                               |
| `Lembos.ServiceDefaults.Api`           | Error mapping and resource-server auth — taken by services with an API                                                          |
| `Lembos.ServiceDefaults.Data`          | Migrate-at-startup — taken by services owning a database                                                                        |
| `Lembos.ServiceDefaults.Temporal`      | Temporal client and worker wiring, with tracing — taken by services running workflows                                           |
| `Lembos.Mail`                          | How the relay is reached and the look of every message the platform sends — Identity writes account mail, the Worker sends it   |
| `Lembos.WorkflowTriggers`              | The durable handoff between a commit and the workflow it owes — taken by services that start workflows                          |
| `Lembos.WorkflowTriggers.Abstractions` | The trigger contract alone, with no dependencies — taken by layers that owe workflows, like the Orchestrator's Application      |
| `Lembos.Mcp.Server`                    | Where a person's AI tool connects: signs them in and answers its read tools                                                     |
| `Lembos.Mcp.Tools`                     | The read tools, generated from the published schema, and the query each one sends                                               |
| `Lembos.Platform.Worker`               | The platform's workflows: tool runs, checks, drift, notifications, webhooks, directory sync, retention                          |
| `Lembos.Integrations.Ci`               | The program a team's CI pipeline runs to register a build, with its GitHub, GitLab and Azure Pipelines wrappers                 |
| `Lembos.AppHost`                       | Aspire composition: Postgres, Redis, Temporal, MailPit, webhook-tester, Floci for AWS, Azure and GCP, the gateway, the services |
| `Lembos.AppHost.Proxy`                 | The development gateway: one hostname per service, in front of hosts whose ports the app host allocates                         |
| `Lembos.Setup`                         | The chart's setup job, and the app host's secret generator: makes every key, certificate and secret exist once, keeping what is |

`src/` holds one folder per component — `AppHost`, `Identity`, `Mcp`, `Orchestrator`, `Portal`, `Worker`, `Setup`,
`Integrations` — plus `Shared` for the libraries more than one service takes and `ServiceDefaults` for the four hosting
packages, which are split by what a consumer would otherwise be forced to depend on
([ADR009](./docs/architecture-decisions/adr009-api-surface-and-service-defaults.md)). `tests/` mirrors it.

The Worker is laid out by the work it runs, not by the Orchestrator's modules. `Workflows` holds one folder per
workflow family. `Tools` holds what runs a level: the module tools (Terraform and OpenTofu) and Helm, with what every
tool shares under `Execution`. `Hosting/Workers` holds one worker per task queue.

---

## Contributing

For more information on contributing to this repo, read [the contribution documentation](./CONTRIBUTING.md) and [the Code of Conduct](https://github.com/lembosproj/.github/blob/main/CODE_OF_CONDUCT.md).

---

## License

Lembos is released under the **[Apache License 2.0](./LICENSE)**.

Copyright © 2024-present **The Lembos Project Owners**.

Contributors sign our **[Contributor License Agreement (CLA)](./CLA.md)** on their first pull request.
