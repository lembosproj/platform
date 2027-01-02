# Lembos — guide for Claude

Lembos is an Internal Developer Platform on .NET 10 and Aspire. The Orchestrator is the only writer
of platform business state; the Portal, Identity Server, MCP Server and Platform Worker are its callers. Read
[README.md](./README.md) for the project table, `docs/getting-started.md` to run it, and
`docs/platform-configuration.md` for the contract the services share.

## Where answers live

| Question                          | Look in                                                                  |
|-----------------------------------|--------------------------------------------------------------------------|
| How does a Module behave?         | `docs/domain/<module>/` — README, structural-model, lifecycle, behaviors |
| Why is it built this way?         | `docs/architecture-decisions/adr0NN-*.md` (index in its README)          |
| What is proposed but not built?   | `leps/NNNN-*/README.md`                                                  |
| What does the platform do?        | `docs/features.md`                                                       |
| How should code and comments read | `docs/code-conventions.md`                                               |

The ADRs that decide day-to-day work: **ADR008** (Application layer: contracts, pipeline,
read/write split), **ADR009** (GraphQL as the published artifact), **ADR017** (Portal page
conventions), **ADR003/004** (aggregates and versioned entities), **ADR006** (authorization),
**ADR007** (Temporal and the trigger table).

## Commands

```shell
dotnet build Lembos.slnx
dotnet format Lembos.slnx --verify-no-changes          # CI fails on any diff
./scripts/export-schema.sh                              # after any GraphQL-visible change; CI diffs it
./scripts/export-platform-schema.sh                     # after any PlatformConfig change; CI and the chart diff it
./scripts/third-party-notices.sh                        # after any package change; every image ships the notices
dotnet test --project tests/<Project>                   # one test project (Microsoft.Testing.Platform)
dotnet test --project tests/<Project> --filter "FullyQualifiedName~ApiTests"
dotnet test --solution Lembos.slnx                      # everything; integration tests need Docker
aspire start / aspire stop                              # run the platform (Docker must be up)
aspire agent init --agents claude --scope global --skills playwright-cli,dotnet-inspect  # optional skills, per user
./scripts/build-images.sh --tag dev                     # the six images (src/*/Dockerfile)
```

The `ci-check` skill runs the same gates as `.github/workflows/pr-validation.yml`.

## Rules that apply everywhere

- **Layering** (pinned by `LayeringTests`): Domain → Application → Infrastructure → host. Application
  references nothing that knows about a database, transport or Temporal.
- **A request lives in the same file as its handler.** Commands are `ICommand<TSelf>`, queries
  `IQuery<TSelf, TResponse>` from `Application.Common`. Every request carries
  `[RequiresPermission(PermissionNames.X)]`; the build fails without one.
- **Writes go through repositories, reads through read stores** (or a Domain `I…Reader` when the query
  must ask the aggregate). A query handler that touches a repository fails `QueryLayeringTests`.
- **Closed sets cross the wire as strings** and are parsed in `RequestMapping`, whose errors name the
  accepted values; filters too (`ToFilter`), refusing what is not in the set. Where the string is declared it carries
  `[AcceptedValues(typeof(TheSet))]`, which the schema lists. Validators check shape only.
- **A rule with one definition is never re-implemented as SQL.** Narrow in SQL, then ask the aggregate.
- **Commands an activity calls are idempotent** by state comparison — not by the concurrency token.
- **Events that imply cross-service work** are mapped in `WorkflowTriggerMap.For`, never a handler.
- **The exported schemas are the contract.** `Lembos.Orchestrator.GraphQL.Client/Public/schema.graphql` (public,
  copied to `contracts/orchestrator.schema.graphql` for consumers) and `…/Internal/schema.graphql` (the platform's own:
  internal permissions and subscriptions, ADR009) are regenerated, never hand-edited. Portal pages declare their own
  selection in `…/Public/Operations`; the Worker's documents, and the Portal watcher's, are in
  `…/Internal/Operations`.
- **The Helm chart lives in [lembosproj/deploy](https://github.com/lembosproj/deploy)** and pulls the images a
  version tag publishes here. A `PlatformConfig` setting is also a chart value: the chart copies
  `contracts/platform-values.schema.json` and its CI diffs the copy, so export it. A secret added to
  `LocalSetupSpec` is also one in the chart's setup spec, and nothing checks that pair.
- **Migrations**: every model change adds a migration of its own. A migration on `main` is never edited,
  regenerated or deleted: installations have run it. See the `ef-migrations` skill.

## Code style

- Comments say **why**, never what. No restating, no narration, no template leftovers, no commented-out
  code. Cite decisions by number: `see ADR007`. Code cites ADRs, never LEPs.
- **Plain English** for names, comments, docs and messages: direct, active, one idea per sentence, no idioms or rare
  words, no names whose everyday meaning differs — readers include non-native speakers (`docs/code-conventions.md`).
- XML `<summary>` only where the name does not carry the meaning; `<remarks>` for the reasoning.
- `// ── Section ──` banners partition long files (aggregates, seeders, DI).
- Match the surrounding file's density and idiom; Orchestrator.Domain is the reference.

## Tests

- MSTest (`MSTest.Sdk`), `Assert.*` — no assertion library. bUnit for Portal components.
- Domain tests use `// Given` / `// When` / `// Then`. Guard tests carry a `// Why:` comment saying what
  silent failure they prevent.
- Persistence tests use SQLite in memory (`OrchestratorDatabase`), never EF's InMemory provider.
- Handler tests construct handlers directly; pipeline behavior is covered by `Composition/` tests.

## Docs travel with code

- Change an aggregate → update its `docs/domain/<module>/` pages in the same change.
- An ADR is **rewritten in place** to describe the decision in force; no "superseded" chains.
- When a LEP's work ships, its decision moves into an ADR and the LEP section is removed.
- Markdown must pass `markdownlint` with `.markdownlint.json`.

## Commits and PRs

Conventional prefixes — `feat:`, `fix:`, `refactor:`, `perf:`, `docs:`, `style:`, `test:`, `chore:`,
`BREAKING CHANGE:` — with a body explaining why. PRs follow `.github/pull_request_template.md`.

## Project skills

| Skill                 | Use when                                                               |
|-----------------------|------------------------------------------------------------------------|
| `ci-check`            | Before pushing: build, format, schema, tests — the CI gates locally    |
| `add-operation`       | Adding or changing an Orchestrator command, query or GraphQL field     |
| `change-domain-model` | Changing an aggregate, value object, domain event or invariant         |
| `ef-migrations`       | Adding a migration after a model change                                |
| `add-portal-page`     | Building or changing a Portal page, dialog or GraphQL client operation |
| `draw-icons`          | Choosing or replacing a Phosphor icon for a concept or a module        |
| `architecture-docs`   | Writing an ADR, a LEP, or updating domain docs                         |
| `prepare-pr`          | Writing the commit message and PR description                          |
| `aspire*`             | Starting, stopping and observing the running platform                  |

The `conventions-reviewer` agent reviews a diff against these rules.

`.claude/settings.json` enables Microsoft's `dotnet` plugin from the
[dotnet/skills](https://github.com/dotnet/skills) marketplace: the Roslyn language server (LSP) for
go-to-definition, find-references and diagnostics on `.cs`/`.razor`, plus a binding-aware
`csharp-refactoring` skill. Prefer it over text search for renames and "who calls this".
