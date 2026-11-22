#!/usr/bin/env bash
# Puts the CI program for this runner on disk, verified against the digest its release recorded, and writes
# `path=<file>` to stdout for the calling step to read. Every CI system's wrapper beside this file runs it.
#
# The program is pulled from the platform release the wrapper is pinned to: the release publishes it as an OCI
# artifact, one layer per runner platform, titled lembos-ci-<rid> (release.yml, `ci`). Plain curl and the registry
# API rather than a registry client, because runners have curl and jq on Linux and Windows alike and nothing else
# is worth installing for two requests.
#
#   LEMBOS_CI_VERSION        the release, as its tag vX.Y.Z; the GitHub Action's own ref when unset
#   LEMBOS_CI_OS             Linux or Windows; RUNNER_OS when unset, then this machine's own
#   LEMBOS_CI_ARCH           X64 or ARM64; RUNNER_ARCH when unset, then this machine's own
#   LEMBOS_REGISTRY_TOKEN    a token the registry accepts for pulling; anonymous is tried when it is refused
#   LEMBOS_CI_REGISTRY       https://ghcr.io unless a team mirrors the artifact elsewhere
#   LEMBOS_CI_REPOSITORY     lembosproj/platform/ci likewise
#
# A failure exits 2 with one line on stderr, written as the CI system's own error when the program's PipelineReport
# would write one: a workflow command under GitHub Actions, a logging command under Azure Pipelines, plain text
# anywhere else. stdout is kept for `path=`, so a wrapper whose CI system reads commands only from stdout passes
# stderr on to it.
set -euo pipefail

fail() {
  case "${GITHUB_ACTIONS:-}/${TF_BUILD:-}" in
    [Tt]rue/*) echo "::error title=Lembos::$1" >&2 ;;
    */[Tt]rue) echo "##vso[task.logissue type=error]$1" >&2 ;;
    *) echo "Lembos: $1" >&2 ;;
  esac
  exit 2
}

lower() { tr '[:upper:]' '[:lower:]' <<< "$1"; }

ref="${LEMBOS_CI_VERSION:-${GITHUB_ACTION_REF:-}}"
case "$ref" in
  v[0-9]*.[0-9]*.[0-9]*) version="${ref#v}" ;;
  *) fail "Pin to a platform release tag, such as v0.3.0: the program fetched is the one that release published, and '${ref:-no version}' names none." ;;
esac

# Each CI system spells the platform its own way — X64 on GitHub, Windows_NT on Azure Pipelines, x86_64 from uname
# where nothing names it, as on GitLab — so each spelling is taken rather than asking every wrapper to translate.
os="${LEMBOS_CI_OS:-${RUNNER_OS:-$(uname -s)}}"
arch="${LEMBOS_CI_ARCH:-${RUNNER_ARCH:-$(uname -m)}}"

case "$(lower "$os")" in
  linux*) rid=linux ;;
  windows* | mingw* | msys* | cygwin*) rid=win ;;
  *) rid="" ;;
esac
case "$(lower "$arch")" in
  x64 | x86_64 | amd64) [ -z "$rid" ] || rid="$rid-x64" ;;
  arm64 | aarch64) [ -z "$rid" ] || rid="$rid-arm64" ;;
  *) rid="" ;;
esac
case "$rid" in
  linux-*) file="lembos-ci-$rid" ;;
  win-*) file="lembos-ci-$rid.exe" ;;
  *) fail "The program runs on Linux and Windows, x64 or ARM64; this runner is $os/$arch." ;;
esac

registry="${LEMBOS_CI_REGISTRY:-https://ghcr.io}"
repository="${LEMBOS_CI_REPOSITORY:-lembosproj/platform/ci}"
artifact="${registry#*://}/$repository:$version"

directory="${RUNNER_TOOL_CACHE:-${RUNNER_TEMP:-/tmp}}/lembos-ci/$version"
target="$directory/$file"
mkdir -p "$directory"

# A pull token, by the registry's own challenge: whatever realm and service it names, so a mirror that is not GHCR
# works the same way, and a registry that asks for nothing gets nothing.
bearer() {
  local challenge realm service
  challenge="$(curl -sS -o /dev/null -D - "$registry/v2/" | tr -d '\r' | grep -i '^www-authenticate: bearer' || true)"
  [ -n "$challenge" ] || return 0
  realm="$(sed -E 's/.*realm="([^"]+)".*/\1/' <<< "$challenge")"
  service="$(sed -E 's/.*service="([^"]+)".*/\1/' <<< "$challenge")"

  local url="$realm?service=$service&scope=repository:$repository:pull" answer=""
  if [ -n "${LEMBOS_REGISTRY_TOKEN:-}" ]; then
    answer="$(curl -fsS -u "token:$LEMBOS_REGISTRY_TOKEN" "$url" 2>/dev/null || true)"
  fi
  [ -n "$answer" ] || answer="$(curl -fsS "$url" 2>/dev/null || true)"
  [ -n "$answer" ] || return 0
  jq -r '.token // .access_token // empty' <<< "$answer"
}

token="$(bearer)"
auth=()
[ -z "$token" ] || auth=(-H "Authorization: Bearer $token")

status="$(curl -sS -o "$directory/manifest.json" -w '%{http_code}' ${auth[@]+"${auth[@]}"} \
  -H 'Accept: application/vnd.oci.image.manifest.v1+json' "$registry/v2/$repository/manifests/$version")"
[ "$status" = 200 ] || fail "Could not read $artifact (HTTP $status). Release $ref may predate the CI program, or this job's token cannot pull it."

digest="$(jq -r --arg file "$file" \
  '.layers[] | select(.annotations["org.opencontainers.image.title"] == $file) | .digest' "$directory/manifest.json")"
[ -n "$digest" ] || fail "$artifact carries no $file."

# The file is kept per version, so a second step in the same job reuses it — but only once it hashes to the digest
# the release recorded, which is the check that matters whether it was just downloaded or not.
hash_of() { echo "sha256:$(sha256sum "$1" | cut -d' ' -f1)"; }

if [ ! -f "$target" ] || [ "$(hash_of "$target")" != "$digest" ]; then
  # Redirects are followed to the blob store without the registry's token: curl drops it on a change of host.
  curl -fsSL ${auth[@]+"${auth[@]}"} -o "$target.part" "$registry/v2/$repository/blobs/$digest" \
    || fail "Could not download $file from $artifact."
  [ "$(hash_of "$target.part")" = "$digest" ] || fail "$file from $artifact does not match its digest $digest."
  mv "$target.part" "$target"
  chmod +x "$target"
fi

echo "path=$target"
