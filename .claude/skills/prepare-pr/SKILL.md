---
name: prepare-pr
description: >-
  Write the commit message and pull request for a Lembos change — conventional prefix, a body that
  explains why, and a description filled from .github/pull_request_template.md — after confirming
  the CI gates pass. Use when asked to commit, write a commit message, open or draft a PR, or
  summarize a branch for review.
---

# Prepare a commit and PR

## 1. Gate

Run the `ci-check` skill first, scoped to what changed. Do not describe a change as tested if a step
was skipped — say which and why.

## 2. Review your own diff

```bash
git diff origin/main...HEAD --stat
git diff origin/main...HEAD
```

Look for: comments that restate code, leftover debug output, commented-out code, a schema diff that
was not intended, a migration that contains more than the model change or edits an existing one, docs that the
change made stale (`docs/domain`, ADRs, `docs/features.md`). For a larger change, ask the
`conventions-reviewer` agent to review it.

## 3. Commit message

```text
<type>: <imperative summary, lower case, no trailing period>

<Why the change was needed and what it does, in prose wrapped at ~72 columns.
Name the ADR or LEP section it implements. For a multi-part change, one short
paragraph or bullet group per part, as in the history.>
```

Types (from the PR template): `feat`, `fix`, `perf`, `refactor`, `docs`, `style`, `test`, `chore`,
and `BREAKING CHANGE:` for a change consumers must act on — including a breaking diff to
`contracts/orchestrator.schema.graphql` (the public schema; the internal one promises nothing outside the platform).

Match the existing history (`git log --format='%s%n%n%b' -10`): the subject is short, the body
carries the reasoning, and a fix says what was wrong and why the fix is the right one.

## 4. PR

Title: same format as the commit subject. LEPs use `LEP: <title>`.

Body — fill `.github/pull_request_template.md` section by section:

- **Summary of Change** — what and why, two or three sentences.
- **PR Type** — tick exactly the types that apply. Leave the **CLA Signed** box for the human author
  to tick; it is a personal legal agreement, not something to assert on their behalf.
- **Related Issues** — `Resolves #N` if there is one; otherwise remove the placeholder line.
- **Description of Changes** — grouped by layer or by ADR section; call out schema changes,
  migration regeneration, and new permissions explicitly, since reviewers must look at those.
- **Checklist** — tick only what is true.
- **Additional Context** — screenshots for Portal changes (light and dark), anything deferred.

Do not open the PR unless asked; drafting the text is the default.
