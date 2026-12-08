#!/usr/bin/env bash
# Exports the Orchestrator's GraphQL schemas (ADR009): the two its clients are generated from, Public/schema.graphql and
# Internal/schema.graphql in the client project, and the contract, contracts/orchestrator.schema.graphql: the public
# schema without the fields shaped for the Portal.
#
# The contract is the published artifact: consumers generate their clients from it, so it is committed and a change to
# it has to be a deliberate, reviewable diff. The internal one carries no promise to anybody
# outside the platform, so it is not published; it is committed and checked the same way so it never drifts from the
# code. pr-validation re-runs this and fails if the working tree moves.
#
# Building the schema needs no database and no workflow engine — it is composition, not execution. The host
# still binds and validates its configuration on the way there, so the values below stand in for what a
# deployment would supply. They are deliberately unusable: nothing on this path should be able to reach a
# real service.
#
# The Temporal address is here for the same reason as the connection string, and was missing until the
# Orchestrator started requiring a Temporal client — at which point this script failed with a configuration
# error rather than anything about schemas, which is a confusing way to be told to add a variable.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
client="$root/src/Orchestrator/Lembos.Orchestrator.GraphQL.Client"

# Set through `env` rather than as a prefix assignment: the connection-string key contains a hyphen, which
# is not a valid shell identifier.
# ASPNETCORE_ENVIRONMENT is set for the same reason as the values below: composing a schema stores nothing,
# so the host's insistence on a Data Protection certificate outside Development is a rule about deployments
# rather than about this path. Supplying a throwaway certificate instead would mean generating one in CI to
# satisfy a check on a code path that never encrypts anything.
export_schema() {
    local output="$1"
    shift

    env \
        LEMBOS_SKIP_MIGRATIONS=1 \
        ASPNETCORE_ENVIRONMENT=Development \
        Identity__ClientSecret="schema-export-only" \
        "ConnectionStrings__orchestrator-db=Host=localhost;Port=5432;Database=schema-export-only;Username=none;Password=none" \
        "ConnectionStrings__temporal=localhost:7233" \
        dotnet run --project "$root/src/Orchestrator/Lembos.Orchestrator.Api" --no-launch-profile -- \
        schema export --output "$output" "$@"

    # The exporter also writes a settings sidecar naming a localhost transport. That URL is whatever machine
    # ran the export, so it is not something to publish alongside the schema.
    rm -f "${output%.graphql}-settings.json"

    echo "Wrote $output"
}

export_schema "$client/Public/schema.graphql"
export_schema "$client/Internal/schema.graphql" --schema-name internal
# The published contract: the public schema without the fields shaped for the Portal (ADR009).
export_schema "$root/contracts/orchestrator.schema.graphql" --schema-name contract
