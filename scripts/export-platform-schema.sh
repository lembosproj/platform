#!/usr/bin/env bash
# Exports the platform contract's JSON schema to contracts/platform-values.schema.json.
#
# That file is what the Helm chart in lembosproj/deploy copies into its values.schema.json, so a setting added
# to PlatformConfig and not to the chart fails the chart's CI rather than being a key the chart silently never
# sends. It is committed, and pr-validation re-runs this and fails if the working tree moves — the same
# protection the exported GraphQL schema has.
#
# The app host writes it and exits before composing anything: no containers, no dashboard, no secrets made.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
output="${1:-$root/contracts/platform-values.schema.json}"

dotnet run --project "$root/src/AppHost/Lembos.AppHost" --no-launch-profile -- \
    platform-schema export --output "$output"
