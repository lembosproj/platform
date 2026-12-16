---
name: ci-check
description: >-
  Run the same gates as the PR Validation and Markdownlint workflows locally — restore, build,
  dotnet format, exported schema and third-party notice freshness, tests, markdownlint — fastest-failing first, and
  fix what fails. Use before committing or pushing, when asked to "check", "verify", "validate", or
  "make CI green", or after a CI failure to reproduce it.
---

# CI check

Mirrors `.github/workflows/pr-validation.yml` and `.github/workflows/markdownlint.yml`. Run the steps
in order; stop at the first failure, fix it, and re-run from that step.

## 0. Scope the run

```bash
git status --short
git diff --name-only origin/main...HEAD
```

Decide what is affected:

| Changed                                                           | Needs                                         |
|-------------------------------------------------------------------|-----------------------------------------------|
| Only `*.md`                                                       | Step 6 only (pr-validation ignores `**.md`)   |
| `src/Orchestrator/` (Application, GraphQL, Api)                   | All steps, including schema export            |
| `src/Orchestrator/` Domain or Infrastructure                      | All steps; check migrations (`ef-migrations`) |
| `src/Portal/`, `src/Shared/Lembos.Components`, client `.graphql`  | Build, format, Portal tests                   |
| `src/Worker/`                                                     | Build, format, Worker tests                   |
| `Directory.Packages.props`, a `PackageReference`, `global.json`   | Build, third-party notices (step 3)           |

## 1. Restore and build

```bash
dotnet restore Lembos.slnx
dotnet build Lembos.slnx --no-restore
```

`TreatWarningsAsErrors` is on solution-wide, and `NuGetAudit` (mode `all`, level `moderate`) turns a
known-vulnerable transitive package into a build failure. Fix the cause; do not add `NoWarn` or
`#pragma` to get past one.

## 2. Format

```bash
dotnet format Lembos.slnx --verify-no-changes --no-restore
```

If it fails, apply it and review the diff — the fix is mechanical, but read it:

```bash
dotnet format Lembos.slnx --no-restore
git diff --stat
```

For a quicker pass on just what you touched: `dotnet format Lembos.slnx --include <file> [<file>...]`.

## 3. Exported schemas

Required whenever anything visible in GraphQL changed — a contract record, a read model, a
`[QueryType]`/`[MutationType]`/`[ObjectType<T>]` class, an enum in `Lembos.Core` — and whenever
`PlatformConfig` changed, because the Helm chart copies the platform values schema.

```bash
./scripts/export-schema.sh
./scripts/export-platform-schema.sh
./scripts/export-event-schemas.sh
git diff --exit-code -- contracts/ src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/
```

A diff here is not a failure to suppress: commit the regenerated files. Read the diff — a renamed
command is a renamed schema input, and that is a breaking change for consumers (ADR008, ADR009); a
changed platform key is a change the chart in lembosproj/deploy has to take in the same release.
None of them needs a database or Temporal: the GraphQL export composes the Orchestrator host, the event
export writes from the catalog's records before composing anything, and the platform export runs the app host
far enough to write the file and exits.

Required too whenever a package changed — a version in `Directory.Packages.props`, a `PackageReference` added or
removed, a Dependabot bump — because every image ships `THIRD-PARTY-NOTICES.txt`, the notices its packages'
licences require to go with the copy:

```bash
./scripts/third-party-notices.sh
git diff --exit-code -- THIRD-PARTY-NOTICES.txt
```

A diff here is the new package's notice: commit it.

## 4. Targeted tests first

Run the projects that cover what changed before the full suite. Fast, no Docker:

```bash
dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Domain.Tests
dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Application.Tests
dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Api.Tests          # schema surface, layering
dotnet test --project tests/Portal/Lembos.Portal.Components.Tests
dotnet test --project tests/Worker/Lembos.Platform.Worker.Tests
dotnet test --project tests/Shared/Lembos.WorkflowTriggers.Tests
dotnet test --project tests/AppHost/Lembos.AppHost.Tests
dotnet test --project tests/Identity/Lembos.Identity.Server.Tests
```

Narrow further with `--filter "FullyQualifiedName~ReleaseTests"`.

Guard tests that commonly fail after an Orchestrator change, and what they mean:

| Test                                                         | Means                                                                                                                  |
|--------------------------------------------------------------|------------------------------------------------------------------------------------------------------------------------|
| `SchemaSurfaceTests.EveryContractIsExposedOrDeclaredPending` | New contract has no GraphQL field — add one, or list it in `tests/Orchestrator/Lembos.Orchestrator.Api.Tests/PendingOperations.txt` |
| `SchemaSurfaceTests.PendingOperationsHasNoStaleEntries`      | A pending entry is now exposed — delete its line                                                                       |
| `SchemaSurfaceTests.EveryResolverDeclaresItsPermission`      | A node field lacks `[FieldPermission(...)]`                                                                            |
| `SchemaSurfaceTests.TheExportedSchemaMatchesTheBuiltSchema`  | Run `./scripts/export-schema.sh`                                                                                       |
| `ContainerCompositionTests.*`                                | A new service or abstraction is not registered in `DependencyInjection.cs`                                             |
| `QueryLayeringTests`                                         | A query handler reaches a repository or the unit of work                                                               |
| `PermissionWiringTests`                                      | A request lacks `[RequiresPermission]` or names an unknown permission                                                  |
| `PipelineTests`                                              | Behavior order or a request marked neither `ICommand` nor `IQuery`                                                     |
| `MigrationSnapshotTests` (Api and Identity test projects)    | The EF model changed without a migration — add one with the `ef-migrations` skill                                      |

## 5. Full suite

```bash
dotnet dev-certs https --trust      # once per machine; integration tests validate the dev certificate
dotnet test --solution Lembos.slnx --no-build --no-progress --output detailed \
  --hangdump --hangdump-timeout 10m
```

`Lembos.IntegrationTests` boots the AppHost through `Aspire.Hosting.Testing` and needs Docker. It
picks its own gateway ports, so it can run beside `aspire start`. On Linux, if HTTPS calls fail with
certificate errors, export `SSL_CERT_DIR=$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs` as CI does.
Its `Portal/` tests drive the installed Chrome through Playwright; `LEMBOS_E2E_HEADED=1` shows the window, and a
failing one keeps a screenshot among the test results.

A failing test is never "flaky" until proven: rerun it once alone, and if it fails again, it is real.
Never skip, ignore, or delete a test to get green.

## 6. Markdown

```bash
npx --yes markdownlint-cli@0.49.1 '**/*.md'
```

Config is `.markdownlint.json`; the version matches the pin in `.github/workflows/markdownlint.yml` — keep
them in step. What is skipped (`.claude/`, the template LEP, any `node_modules`) is listed once, in
`.markdownlintignore`, which the CLI reads on its own; do not add `--ignore` here or in the workflow.

## Report

Finish with one line per step: passed, failed (with the failing test or file), or skipped and why.
If something could not run in this environment (no Docker, no .NET SDK), say so explicitly rather
than reporting it as passed.
