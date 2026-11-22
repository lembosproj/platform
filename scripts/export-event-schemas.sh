#!/usr/bin/env bash
# Exports the webhook event catalog's JSON schemas to contracts/events/, one file per type and version.
#
# Those files are the contract with every receiver of a group's webhooks: each event's dataschema names the published
# copy, and a receiver validates against it. They are committed, and pr-validation re-runs this and fails if the working
# tree moves — the same protection the exported GraphQL schema has. A type the catalog no longer has loses its file.
#
# The records are the whole input, so the Orchestrator writes them and exits before composing anything: no
# configuration, no database.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
output="${1:-$root/contracts/events}"

dotnet run --project "$root/src/Orchestrator/Lembos.Orchestrator.Api" --no-launch-profile -- \
    event-schemas export --output "$output"
