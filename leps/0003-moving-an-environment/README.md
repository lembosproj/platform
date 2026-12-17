---
title: Moving an Environment
status: implementable
authors:
  - '@craftsman-lembos'
owners:
  - '@craftsman-lembos'
project-areas:
  - craftsmen
creation-date: 2026-12-17
---

# LEP: Moving an Environment

- [Summary](#summary)
- [Motivation](#motivation)
  - [Goals](#goals)
  - [Non-Goals](#non-goals)
- [Proposal](#proposal)
- [Design Details](#design-details)
- [Release Plan](#release-plan)
- [Dependencies](#dependencies)
- [Alternatives](#alternatives)

## Summary

Some changes to an environment cannot be made in place. A new region, a new cluster or a new network replaces what
the environment's slots stand on, and what is placed in those slots goes with them. Today Lembos plans such a change
as if the slots were untouched, and moving an environment takes a teardown, a publish and a Recreate per slot, with
nothing leading from one step to the next.

This LEP makes moving an environment one guided action, and fixes what the steps around it lack:

1. **The impact is shown.** A draft that replaces what slots stand on says which slots and which placements it takes
   with it, and offers the way through, or refuses with the reason.
2. **A move is one workflow:** placements away, slots down, the foundation replaced, slots built, placements back, in
   order, under one approval.
3. **Bringing a torn-down environment back is one action,** and a publish over one says it builds nothing.
4. **A teardown waits only when it should.** No grace where nothing was built, and a grace someone may skip, with a
   reason kept.
5. **Every run that ended short has one next step,** including running the version in force again without a new
   version.
6. **Any two versions can be compared,** so the impact of a change is read, not guessed.

## Motivation

Moving the sandbox to another Azure region during the AKS install test (2026-11-25) showed each gap in turn:

- The draft that changed `location` planned the foundation as nine resources replaced and listed the `default` slot
  as "unchanged", though its namespace lived in the cluster being replaced and its identity in the resource group
  being deleted. The apply would have destroyed the cluster and then failed. The draft was not published.
- After tearing the environment down, publishing the new version succeeded and built nothing, by design (ADR012). The
  publish sheet still showed the preview planned before the teardown and did not say the publish would build nothing.
  The way back was each slot's Recreate, reached only from the slot. The overview read "Last build Succeeded" over a
  foundation that no longer stood.
- The slot stayed "draining" after the teardown, though there was nothing left to drain.
- The teardown waited out a database's ten-minute grace, although the database had never been built: its only release
  had failed.
- A resource whose release failed at plan could be run again only by publishing an unchanged spec version.
- Each version was told apart from the one before only by its notes, or by opening both.

Each of these makes a careful change slow and a careless one possible. Moving an environment is rare, which is why it
should be guided rather than remembered.

### Goals

- A draft environment version that replaces what its slots stand on says so before it is published: which slots, and
  which placements in them, it takes with it.
- Such a change is either made as one move, under one approval, or refused with the reason. It is never applied
  halfway.
- A torn-down environment comes back with one action, and a publish over one offers it.
- A preview planned before the state it planned against changed is marked stale and not shown as current.
- A teardown that completes clears its slots' drain.
- A placement that never stood has no grace to wait. A grace can be skipped by someone who may tear the placement
  down, with a reason kept in the audit log.
- Every run that ended short, and every instance that failed, drifted, was deleted or was torn down, offers one next
  step that says what it does and whether it needs a new approval. Running the spec version in force again needs no
  new version.
- Any two versions of a spec, environment, blueprint or API can be compared, and a publish sheet shows the draft
  against the version in force.

### Non-Goals

- **Moving data.** A move that replaces a database destroys it and makes a new one, as retention allows. Copying the
  data across is the team's, with the tools of their database and their cloud. The move refuses where retention does
  not allow the destroy.
- **Moving between clouds.** An environment's blueprint is for one cloud. Moving to another is a new environment.
- **A partial import of a blueprint's interface** (AKS finding 58) and **input sheets that offer only what applies**
  (finding 31). Both are about authoring blueprints, not about moving, and are better as issues of their own.

## Proposal

### 1. The impact of a foundation change

A preview already plans each level a draft changes, against the live account. It gains an **impact** for each level:

- **In place:** the level's resources change without replacing what other levels read.
- **Replaces what slots stand on:** the plan replaces or deletes a resource whose outputs a slot's level reads (the
  cluster it is in, the network, the resource group its identity is in), or the target a slot's work runs on.

For the second, the impact lists each slot that stands on it, each placement in those slots (the components and
resources placed there, with their owners), and what the move would do to each: redeploy it, destroy and make it
again as its retention allows, or refuse because its retention does not allow the destroy.

The publish sheet shows the impact and offers the way through: **Publish as a move**, or keep the draft. It never
publishes such a version as an ordinary build, which would apply the foundation over standing slots and fail midway.

### 2. A move is one workflow

Publishing as a move starts one workflow (ADR012), approved once over its whole plan:

1. Each placement on the affected slots is taken away, as a teardown is today: decommission policy asked, retention
   honoured.
2. Each affected slot's level is destroyed.
3. The foundation is applied as the new version asks.
4. Each slot is built again.
5. Each placement is released again with the spec version in force, the same version as before, along the same
   release path, so its gates and approvals still apply.

A step that fails stops the workflow there, with the next step said (section 5). Nothing after it runs on a
foundation that did not stand up. Slots and placements the change does not touch stay as they are.

### 3. Bringing a torn-down environment back

- **Rebuild** on the environment builds its foundation and every slot its teardown took down, as one provision, as
  each slot's Recreate does today. It does not ask per slot.
- A publish over a torn-down environment says that it builds nothing, and offers **Publish and rebuild**. Publishing
  alone stays possible: ADR012's rule that a destroyed slot is not quietly rebuilt holds, and rebuilding is said aloud.
- The environment's header shows a foundation that does not stand, with Rebuild beside it, instead of the last build's
  result.
- A teardown that completes clears its slots' drain. A torn-down slot reads as torn down only.

### 4. A preview that went stale

A preview records the state it planned against. A preview whose environment has since been applied, torn down or
rebuilt is marked stale, shows when and why, and offers a new preview. A publish sheet never shows a stale preview as
the plan it will run.

### 5. One next step for every run that ended short

Lembos already says, for each resource a failed run left standing, whether to adopt it, retry first or replace it. This
extends that to every run that ended short and every instance whose standing is not what its version asks:

| Where | Next step |
| --- | --- |
| A release that failed before anything stood | **Run again** with the spec version in force |
| An instance that drifted | **Run again**, putting back what the version asks |
| An instance deleted outside Lembos | **Run again**, making it again |
| An instance torn down | **Run again**, if its version still names the slot |
| A teardown that stopped | **Tear down again** (exists) |
| A resource left standing that the state lost | **Adopt** or **Replace** (exists) |
| A resource a drift check finds outside the state | **Adopt**, through the same import (finding 38) |

Each next step is one computed field the API serves on the run and on the instance: what it does, why, and whether
it needs a new approval. The Portal shows it, and an agent reads the same field
([LEP 0004](../0004-agents-as-callers/README.md)). Running the version in force again is a run of that version, not a
new version: its plan meets policy and approval as any other.

### 6. Comparing versions

A version's page offers **Compare with** any other version of the same subject: a spec, an environment, a blueprint
or an API. The comparison lists what differs, field by field: input values, bindings, providers, types, the artifact,
the blueprint version, the release path, retention, and for an API its specification document, drawn as a diff. A
publish sheet shows the draft against the version in force, beside its preview.

## Design Details

### How the impact is found

The preview's plan is per level, so the foundation's plan already says which resources it replaces or deletes. A
slot's level reads the foundation's outputs through its inputs, and a slot's targets are generated from the
foundation's (ADR011). A slot stands on a replaced resource when an output it reads comes from that resource, or when
the target it runs on is one the foundation generates and replaces. Where the plan cannot say which outputs a resource
produces, the impact counts every slot as affected and says so, rather than guessing a slot is safe.

### The move's approval

The move is approved once over everything it plans: the placements' destroys, the slots' destroys, the foundation's
apply, the slots' builds and the placements' releases. Each part still asks its own policy as it runs, and a plan that
changes from what was approved asks again, as an apply does today.

### The grace

A placement whose instance never stood, because it never reached Live or its state holds no resources, has no grace.
**Skip the grace** is a command under the placement's teardown permission, with a required reason that the audit log
keeps. Decommission policy is still asked of the destroy, so a policy that requires approval still holds.

### What changes in the decisions in force

- ADR012: a move is a workflow; Rebuild is a provision of the environment; a completed teardown clears its slots'
  drain.
- ADR005 and ADR015: running the spec version in force again is a run, not a new version.
- ADR014 and the delivery domain docs: a preview's impact, a stale preview, the grace that can be skipped.

## Release Plan

Each phase is useful alone, smallest first:

1. **The steps around a move:** no grace where nothing stood, Skip the grace, a teardown clearing its slots' drain,
   Rebuild, Publish and rebuild, a foundation that does not stand shown as such, and stale previews.
2. **One next step for every run that ended short,** with Run again and Adopt from drift.
3. **Comparing versions.**
4. **The impact of a foundation change, and the move.** The largest phase, and the one the others prepare.

Each phase is additive to the public schema, so it lands in minor releases.

## Dependencies

- ADR012 (workflows, teardown, drain, Recreate), ADR011 (generated targets), ADR005 and ADR015 (delivery and
  releases), ADR014 (previews and inputs).
- The AKS install test's findings 31, 34, 35, 38, 48, 49, 51, 58 and 61, as recorded in the maintainers' notes.

## Alternatives

- **Keep the steps, and link them better.** Cheaper: the teardown leads to the publish, the publish to Rebuild. But
  the steps stay separate, so a change that replaces what slots stand on can still be published as an ordinary build
  and fail midway. The impact check is needed either way, and once it exists the move is a small step on from it.
- **Rebuild on every publish.** Simplest for the person publishing, but ADR012 decided that a destroyed slot is not
  rebuilt by a publish, because somebody destroyed it. Publish and rebuild keeps that decision and offers the rebuild
  aloud.
- **An unchanged new version to run again.** What works today. It fills a spec's history with versions that change
  nothing, and tells a reader a change was made when none was.
- **Refuse every change that replaces what slots stand on.** Safe, and the first thing the impact check could do. But
  it leaves the person to tear down and rebuild by hand, which is the path this LEP exists to guide.
