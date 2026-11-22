# contracts

The surfaces this platform publishes, as files rather than as assemblies.

| File                          | What it is                                                                     |
|-------------------------------|--------------------------------------------------------------------------------|
| `orchestrator.schema.graphql` | The Orchestrator's public GraphQL schema. Consumers generate clients from it   |
| `platform-values.schema.json` | The Platform's Configuration Values schema. Helm chart checks against it       |
| `events/*.schema.json`        | The webhook event catalog's data: one JSON Schema per type and version, ADR020 |

These are **generated, committed artifacts**. Regenerate with `./scripts/export-schema.sh`,
`./scripts/export-platform-schema.sh` or `./scripts/export-event-schemas.sh` and commit the result; `pr-validation` re-exports and fails if the working tree moves, so a change here is always a
deliberate, reviewable diff rather than something a rename does silently.

The GraphQL schema is a copy: the export writes it into `src/Orchestrator/Lembos.Orchestrator.GraphQL.Client/Public/`,
where the platform's own client is generated from it, and copies it here. The platform's internal schema stays in that
project's `Internal/` folder; it promises nothing outside the platform, so it is not published (ADR009).
