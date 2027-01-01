#!/usr/bin/env bash
# Writes what each CI system's marketplace publishes for one platform release, from the wrappers beside this file.
# The release workflow runs it and pushes each folder where its marketplace reads it (release.yml, `marketplaces`);
# pull request validation runs it to check and package them without publishing anything.
#
#   build-marketplace-packages.sh <version X.Y.Z> <output directory>
#
#   <output>/github        lembosproj/lembos-action: the action for every command at the root, the one action in
#                          it, as GitHub Marketplace requires, with fetch-ci.sh beside it and the release written in
#   <output>/gitlab        the CI/CD Catalog project: templates/, README.md, LICENSE.md and its own .gitlab-ci.yml
#   <output>/azure-devops  the Visual Studio Marketplace extension, for `tfx extension create`
#
# Every package carries the platform's version as its own, so a team picks the package of the release it runs and
# gets that release's program. Azure DevOps takes only numbers, so a pre-release is refused here for all three.
set -euo pipefail

version="${1:-}"
output="${2:-}"
if [[ ! "$version" =~ ^([0-9]+)\.([0-9]+)\.([0-9]+)$ ]] || [ -z "$output" ]; then
  echo "Usage: $0 <version X.Y.Z> <output directory>" >&2
  exit 2
fi
major="${BASH_REMATCH[1]}" minor="${BASH_REMATCH[2]}" patch="${BASH_REMATCH[3]}"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
license="$here/../../LICENSE"

# Replaces one line of a generated file. A line not found exactly once fails the build: the source has moved on,
# and a package published without the change would run the wrong release or look for the script where it is not.
replace_once() {
  local file="$1" from="$2" to="$3" count
  count="$(grep -cF -- "$from" "$file" || true)"
  if [ "$count" != 1 ]; then
    echo "Expected '$from' once in $file, found it $count times." >&2
    exit 1
  fi
  awk -v from="$from" -v to="$to" \
    '{ at = index($0, from); if (at) $0 = substr($0, 1, at - 1) to substr($0, at + length(from)); print }' \
    "$file" > "$file.next"
  mv "$file.next" "$file"
}

rm -rf "$output"
mkdir -p "$output"

# ── GitHub Marketplace ──
github="$output/github"
mkdir -p "$github"
cp "$here/GitHub/lembos-action/action.yml" "$here/GitHub/lembos-action/README.md" "$here/fetch-ci.sh" "$license" "$github/"
replace_once "$github/action.yml" 'LEMBOS_CI_VERSION: ${{ github.action_ref }}' "LEMBOS_CI_VERSION: v$version"
replace_once "$github/action.yml" '"$GITHUB_ACTION_PATH/../../fetch-ci.sh"' '"$GITHUB_ACTION_PATH/fetch-ci.sh"'

# ── GitLab CI/CD Catalog ──
gitlab="$output/gitlab"
mkdir -p "$gitlab/templates"
cp "$here"/GitLab/templates/*.yml "$gitlab/templates/"
cp "$here/GitLab/README.md" "$here/GitLab/.gitlab-ci.yml" "$gitlab/"
cp "$license" "$gitlab/LICENSE.md"

# ── Visual Studio Marketplace ──
azure="$output/azure-devops"
cp -R "$here/AzureDevOps/extension" "$azure"
cp "$license" "$azure/LICENSE"
# A task loads only what is in its own folder, so each gets its own copy of the code they share.
for task in "$azure"/*/task.json; do
  cp "$here/AzureDevOps/task.js" "$(dirname "$task")/index.js"
  jq --argjson major "$major" --argjson minor "$minor" --argjson patch "$patch" \
    '.version = { Major: $major, Minor: $minor, Patch: $patch }' "$task" > "$task.next"
  mv "$task.next" "$task"
done
jq --arg version "$version" '.version = $version' "$azure/vss-extension.json" > "$azure/vss-extension.json.next"
mv "$azure/vss-extension.json.next" "$azure/vss-extension.json"

echo "Wrote the packages for $version to $output."
