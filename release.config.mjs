// How a release is decided and what it is called (docs/deploying.md).
//
// Every push to main is a candidate: the version comes from the conventional commit
// prefixes since the last tag — feat is a minor, fix and perf a patch, BREAKING CHANGE a major — and a main
// with none of those since the last tag releases nothing.
//
// The plugins are named in full rather than taken from the default list, because the default list includes
// npm, and this repository publishes images and a schema, not a package. The GitHub release carries the
// generated notes and the platform values schema as an asset; the images and the OCI copy of the schema are
// pushed by the workflow before this runs, so a release never names an artifact that is not there.
//
// The notes open as the first release's did, "Lembos <version>", rather than with the preset's linked version and
// date: GitHub shows the date beside the release, and the release page is where the notes are read.
export default {
  branches: ["main"],
  tagFormat: "v${version}",
  plugins: [
    "@semantic-release/commit-analyzer",
    ["@semantic-release/release-notes-generator", { writerOpts: { headerPartial: "# Lembos {{version}}\n" } }],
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
