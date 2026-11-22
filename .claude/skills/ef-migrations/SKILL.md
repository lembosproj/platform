---
name: ef-migrations
description: >-
  Add an EF Core migration for the Orchestrator or Identity Server after a model change, and reset the
  local development database when it ran a migration that has since changed. Use after changing an EF
  configuration, DbSet, owned type, converter or aggregate field; when asked to "add a migration" or
  "update the schema"; or when a service fails at startup with pending model changes.
---

# EF Core migrations

Lembos has shipped, so installations upgrade with `helm upgrade` and each service applies its new
migrations at startup. **Every model change adds a migration of its own.** A migration that is on `main`
has run, or will run, on somebody's database: never edit, regenerate or delete it. `InitialSchema`
is the first release's schema and stays as it is.

| Service      | Context                 | Project (also the startup project)                    | Output dir                       |
|--------------|-------------------------|-------------------------------------------------------|----------------------------------|
| Orchestrator | `OrchestratorDbContext` | `src/Orchestrator/Lembos.Orchestrator.Infrastructure` | `Persistence/Migrations`         |
| Identity     | `ApplicationDbContext`  | `src/Identity/Lembos.Identity.Server`                 | `Infrastructure/Data/Migrations` |

Both have an `IDesignTimeDbContextFactory`, so no host, database or Docker is needed to generate —
the connection string is a placeholder for the Npgsql provider.

## Tooling

`dotnet-ef` is not in a tool manifest. Use whichever is available, matching the EF Core version in
`Directory.Packages.props` (`EfCoreVersion`):

```bash
dotnet ef --version                                   # global tool already installed?
dotnet tool install --global dotnet-ef --version <EfCoreVersion>
```

## Add a migration

Name it for the change, in PascalCase: `AddReleaseWindow`, `RenameSlotToRound`. One change, one
migration. While the change is not merged, the migration is still yours: remove it and add it again
as the model settles, so the branch ends with one.

```bash
dotnet build src/Orchestrator/Lembos.Orchestrator.Infrastructure
dotnet ef migrations add <Name> \
  --project src/Orchestrator/Lembos.Orchestrator.Infrastructure \
  --startup-project src/Orchestrator/Lembos.Orchestrator.Infrastructure \
  --context OrchestratorDbContext \
  --output-dir Persistence/Migrations
```

```bash
dotnet build src/Identity/Lembos.Identity.Server
dotnet ef migrations add <Name> \
  --project src/Identity/Lembos.Identity.Server \
  --startup-project src/Identity/Lembos.Identity.Server \
  --context ApplicationDbContext \
  --output-dir Infrastructure/Data/Migrations
```

To take back the last migration before it is merged, with the same `--project`, `--startup-project`
and `--context`:

```bash
dotnet ef migrations remove --project <project> --startup-project <project> --context <context>
```

`remove` refuses a migration the configured database has applied; reset the local database first
(below).

## Data that changes shape

An installation keeps its rows across an upgrade, so a migration that reshapes data must carry the
rows with it. A column split, a value renamed in a closed set, a JSON payload whose shape changes —
each needs SQL in `Up` (`migrationBuilder.Sql(...)`) that moves the existing data, and `Down` that
moves it back where it can. The seeder only fills empty databases; it never fixes existing ones.

A new non-null column needs a default the existing rows can take, or a nullable step first.

## Check the result

```bash
git status --short -- '*Migrations*'
git diff -- '*ModelSnapshot.cs'
```

- The snapshot diff and the new migration's `Up` contain **only** what you changed in the model.
  Anything else means the model picked up something unintended — find out what.
- No existing migration file shows as modified or deleted.
- Namespace must stay `Lembos.Orchestrator.Infrastructure.Persistence.Migrations` /
  `Lembos.Identity.Server.Infrastructure.Data.Migrations`.
- Generated code is not hand-edited, except for the data SQL above. `dotnet format` leaves migrations
  alone.
- `MigrationSnapshotTests` (in `Lembos.Orchestrator.Api.Tests` and `Lembos.Identity.Server.Tests`)
  compares each design-time model with its snapshot and fails when they differ — it is what tells you
  a migration is missing, and it must pass afterwards.
- Run `dotnet test --project tests/Orchestrator/Lembos.Orchestrator.Application.Tests` — repository tests build
  the schema from the model on SQLite and catch mapping errors the migration will not.

## Reset the local database

A database that applied a migration you then removed or changed cannot be brought forward: EF sees the
migration id as applied and skips the new version. Services migrate at startup
(`Lembos.ServiceDefaults.Data`), so start from an empty database.

Postgres runs as a **persistent** container (`ContainerLifetime.Persistent` in
`src/AppHost/Lembos.AppHost/AppHost.cs`), so `aspire stop` does not remove it. Note that Temporal stores its
state in the same Postgres server, so this also clears workflow history.

```bash
aspire stop
docker ps -a --filter "name=postgres" --format "{{.ID}}  {{.Names}}  {{.Status}}"
docker rm -f <the Lembos postgres container id>       # confirm with the user before removing
aspire start
```

Ask before removing containers — the user may have local data they want to keep. The integration
tests (`Lembos.IntegrationTests`) create their own resources and are unaffected.

## Skipping migrations

`LEMBOS_SKIP_MIGRATIONS=1` makes a service start without migrating. It exists for schema export and
tooling paths (`scripts/export-schema.sh`); do not use it to paper over a migration that fails.
