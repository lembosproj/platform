# Contributing to Lembos

Thank you for your interest in Lembos. All contributors must sign the
[Contributor License Agreement (CLA)](./CLA.md). CLA assistant comments on your first pull request with a link to sign
it, once for every Lembos repository, and the `license/cla` check passes when you have.

## How to contribute

1. Fork the repository.
2. Create a branch for your change.
3. Run the same checks as CI: build, `dotnet format`, the exported schemas, tests and markdownlint.
   [docs/getting-started.md](./docs/getting-started.md) shows how to run the platform.
4. Open a pull request. Fill in [the template](./.github/pull_request_template.md) and use a conventional
   title prefix such as `feat:`, `fix:` or `docs:`.

Small fixes, such as a typo, need no issue first. Open the pull request directly.

## Suggest a change

Open an issue with:

- a clear title and a description of the problem or idea
- examples or mockups, if you have them
- whether you want to build it yourself

For a larger design change, read [leps/README.md](./leps/README.md). A Lembos Enhancement Proposal (LEP) is
where such a change is discussed before it is built.

## What we look for

- **Follow the conventions.** Code follows the [code conventions](./docs/code-conventions.md). Comments say
  *why*, not *what*. The [architecture decisions](./docs/architecture-decisions/README.md) explain the rules
  that the tests check.
- **Few tools and libraries.** Lembos uses a small, realistic set of technologies. A new dependency needs a
  clear reason.
- **Justify large changes.** Refactoring is welcome. A large change must explain what it improves, for
  example the design or the performance.
- **Show reliability and performance gains.** A change that makes Lembos more reliable or faster should
  include a test, a measurement or a benchmark that shows it. A faster change that makes the code harder to
  read gets a closer review.

## Code of Conduct

Everyone who takes part follows the [Code of Conduct](https://github.com/lembosproj/.github/blob/main/CODE_OF_CONDUCT.md).
