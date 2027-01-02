#!/usr/bin/env bash
# Builds the images the Helm chart deploys — the five services and the setup job, from the Dockerfile in each project.
#
#   ./scripts/build-images.sh                       # ghcr.io/lembosproj/platform/<component>:dev, this machine's arch
#   ./scripts/build-images.sh --tag 0.1.0 --push    # and push them
#
# The context is always the repository root: every project references its siblings under src/, and the
# GraphQL client is generated from contracts/ at build time.
#
# The names are the defaults of the chart in lembosproj/deploy — global.image.registry plus each component's
# image.repository — so a tag is the only value an install of these needs to override.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

registry="ghcr.io/lembosproj"
tag="dev"
push=false
platform=""

while [[ $# -gt 0 ]]; do
    case "$1" in
        --registry) registry="$2"; shift 2 ;;
        --tag) tag="$2"; shift 2 ;;
        --platform) platform="$2"; shift 2 ;;
        --push) push=true; shift ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
done

# Image name, then the project it is built from, under src/.
images=(
    "identity      Identity/Lembos.Identity.Server"
    "orchestrator  Orchestrator/Lembos.Orchestrator.Api"
    "mcp           Mcp/Lembos.Mcp.Server"
    "portal        Portal/Lembos.Portal.WebApp"
    "worker        Worker/Lembos.Platform.Worker"
    "setup         Setup/Lembos.Setup"
)

built=()

for entry in "${images[@]}"; do
    read -r name project <<< "$entry"
    image="$registry/platform/$name:$tag"

    args=(--file "$root/src/$project/Dockerfile" --tag "$image")

    # A tag that is a version is the version the build says it is, as a release's is. Any other, `dev` included, is
    # no version .NET accepts, and the Dockerfile's own 0.0.0-dev stands.
    [[ "$tag" =~ ^[0-9] ]] && args+=(--build-arg "VERSION=$tag")
    [[ -n "$platform" ]] && args+=(--platform "$platform")

    # --load for a local build, --push for a published one: a multi-platform build cannot be loaded into
    # the local image store, so the two are alternatives rather than steps.
    if $push; then args+=(--push); else args+=(--load); fi

    echo "==> $image"
    docker buildx build "${args[@]}" "$root"
    built+=("$image")
done

printf 'Built:\n'; printf '  %s\n' "${built[@]}"
