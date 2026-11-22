// How a release is decided and what it is called (docs/deploying.md).
//
// Every push to main is a candidate: the version comes from the conventional commit
// prefixes since the last tag — feat is a minor, fix and perf a patch, BREAKING CHANGE a major — and a main
// with none of those since the last tag releases nothing.
//
// Until 1.0.0 has passed its install test, main is a pre-release channel: 1.0.0-rc.1, then rc.2 for each fix.
// semantic-release refuses a pre-release channel without an ordinary release branch beside it, so `release`
// stands at the first commit and never moves. Once the test passes, branches becomes ["main"] and `release` is
// deleted: the next push releases 1.0.0, because a release branch does not count pre-release tags.
//
// The plugins are named in full rather than taken from the default list, because the default list includes
// npm, and this repository publishes images and a schema, not a package. The GitHub release carries the
// generated notes and the platform values schema as an asset; the images and the OCI copy of the schema are
// pushed by the workflow before this runs, so a release never names an artifact that is not there.
export default {
  branches: ["release", { name: "main", prerelease: "rc" }],
  tagFormat: "v${version}",
  plugins: [
    "@semantic-release/commit-analyzer",
    "@semantic-release/release-notes-generator",
    [
      "@semantic-release/exec",
      {
        // The version the workflow builds and tags with, written where a later job can read it. Runs in a
        // dry run too, which is how the first job learns the number without tagging anything. No shell `${…}`
        // here: the plugin renders the command as a lodash template, which takes every one as JavaScript.
        verifyReleaseCmd:
          "[ -z \"$GITHUB_OUTPUT\" ] || printf 'version=%s\\n' '${nextRelease.version}' >> \"$GITHUB_OUTPUT\"",
      },
    ],
    [
      "@semantic-release/github",
      {
        // No comments on issues and pull requests: they need write permissions on both for a line nobody
        // asked for, and the release notes already link every commit.
        successCommentCondition: false,
        failCommentCondition: false,
        releasedLabels: false,
        assets: [{ path: "contracts/platform-values.schema.json", label: "platform-values.schema.json" }],
      },
    ],
  ],
};
