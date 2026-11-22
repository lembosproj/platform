---
name: architecture-docs
description: >-
  Write or update Lembos's architecture documentation — Architecture Decision Records in
  docs/architecture-decisions, Lembos Enhancement Proposals in leps/, and the living domain docs in
  docs/domain — following their templates, index tables, navigation footers and the rewrite-in-place
  rule. Use when asked to write an ADR or LEP, record a decision, propose a design, move a shipped
  LEP section into an ADR, or bring the domain docs in line with the code.
---

# Architecture documentation

Three kinds of document, each with one job (`docs/code-conventions.md`, "Where the explanation goes"):

| Kind        | Holds                                        | Location                       | Changes when         |
|-------------|----------------------------------------------|--------------------------------|----------------------|
| Domain docs | What the model **is**                        | `docs/domain/<module>/`        | The code changes     |
| ADR         | **Why** it is that way — a decision in force | `docs/architecture-decisions/` | The decision changes |
| LEP         | What is **proposed** or designed, not built  | `leps/NNNN-<slug>/README.md`   | The proposal evolves |

Code cites ADRs (`see ADR007`), never LEPs. ADR numbers are stable addresses — never reuse or
renumber one.

## Writing an ADR

1. **Check first** whether an existing record already owns the subject. ADRs are **rewritten in
   place** to describe the decision now in force — there are no "superseded by" chains. Most
   decision changes are an edit to an existing ADR, not a new one.
2. New record: copy `docs/architecture-decisions/adr000-template.md` to
   `adr0NN-<short-noun-phrase>.md` with the next free number. Front matter:

   ```yaml
   ---
   id: adr-018
   title: "ADR018: <Short Noun Phrase>"
   # prettier-ignore
   description: Architecture Decision Record (ADR) for <one sentence on what it settles>.
   ---
   ```

3. Sections: **Context** (forces in tension, value-neutral), **Decision** (active voice, sub-headed
   by rule; state rejected alternatives and why), **Consequences** split into **Positive** and
   **Negative** — the negatives are mandatory and honest. Read ADR008 or ADR017 for the house voice:
   each rule is stated, then justified by the failure it prevents.
4. Name the enforcing test where one exists ("pinned by `SchemaSurfaceTests`") and say plainly what is
   enforced only by review.
5. Add the row to the right subject table in `docs/architecture-decisions/README.md` (tables are
   grouped by subject, not number) with a "Settles" phrase.
6. Navigation footer, and fix the neighbours' footers so the chain stays unbroken:

   ```markdown
   ---

   ← [ADR017: Portal Page Conventions](./adr017-portal-page-conventions.md) · [Index](./README.md)
   ```

7. Where code depends on the decision, the line that depends on it cites it by number.

## Writing a LEP

1. Copy `leps/NNNN-template/` to `leps/NNNN-<short-descriptive-title>/` with the next number,
   zero-padded.
2. Fill the YAML: `title`, `status` (`implementable` | `implemented` | `deferred` | `rejected` |
   `replaced`), `authors`, `owners` (GitHub handles, quoted `'@name'`), `project-areas`
   (from `.github/CODEOWNERS`, or `core-maintainers`), `creation-date: yyyy-mm-dd`.
3. Sections from the template: Summary, Motivation (Goals / Non-Goals), Proposal, Design Details,
   Release Plan, Dependencies, Alternatives. Remove the template's HTML comments when done.
4. Add the row to the **Current LEPs** table in `leps/README.md`.
5. PR title: `LEP: <title>`.

A `TODO` in code that records an undecided design belongs in a LEP instead.

## When LEP work ships

1. Write the decision into the governing ADR (rewrite it, or a new one).
2. **Remove** the shipped section from the LEP — LEPs hold only what is not yet true.
3. Update the LEP's status if nothing remains (`implemented`), and the `leps/README.md` table.
4. Replace any LEP references in code with the ADR.
5. Update the domain docs and `docs/features.md`.

## Updating domain docs

Each module has `README.md` (purpose, ubiquitous language), `structural-model.md` (aggregates, fields,
references), `lifecycle.md` (create, version, retire), `behaviors.md` (methods, invariants). Delivery
adds `domain-events.md`; Organization adds `permission-reference.md`. Pages chain with
`← previous · [Domain index](../README.md) · next →` footers — keep the chain intact.

Describe what the code does now. Verify every field, method and event name against
`src/Orchestrator/Lembos.Orchestrator.Domain` before writing it.

## Style and lint

- Plain, declarative, specific. No marketing tone, no changelog ("previously…") — say what *is*.
- Link other records relatively (`./adr008-orchestrator-application-layer.md`).
- Lint before committing:

  ```bash
  npx --yes markdownlint-cli@0.49.1 --ignore node_modules --ignore .dotnet --ignore leps/NNNN-template '**/*.md'
  ```

  Inline HTML is limited to `summary`, `details`, `kbd`, `br` (`.markdownlint.json`).
- Docs-only changes use the `docs:` commit prefix and skip the .NET CI job (`paths-ignore: **.md`).
