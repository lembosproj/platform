---
id: adr-001
title: "ADR001: Architecture Decision Record (ADR) log"
# prettier-ignore
description: Architecture Decision Record (ADR) logs as a reference point for the team, and the rules that keep them describing the system as it is.
---

## Context

Big decisions need somewhere to live so the team has a reference point, new members can catch up, and
anyone interested can see why the platform is shaped the way it is.

A log of decisions tends to decay in one of two ways. Either it is never updated, and describes a
system that no longer exists; or it is updated by appending — "superseded in part by", "this record is
kept as written" — until a reader has to replay several records in order to learn what is true today.
Both make the log something people stop trusting.

## Decision

Architecture decisions are recorded as ADRs in `docs/architecture-decisions`, one file per decision.

### An ADR describes the decision in force

An ADR states what is decided **now**. When the decision changes, the record is rewritten to describe the
new one, and the reasoning for the change goes into the record itself — as a rejected alternative if the
old shape is worth remembering, or nowhere if it is not. There are no "superseded" banners and no
changelog sections. Git holds the history.

An ADR describes what the code does. Something designed but not built belongs in a
[LEP](../../leps/README.md), and an ADR that finds itself describing unbuilt behaviour is split: the
built part stays, the rest moves to a LEP.

### Numbers are stable addresses

A number is assigned once and never reassigned, because code cites decisions by number (`see ADR007`).
A new record takes the next free number and joins its subject group in the [index](./README.md), so a
group's numbers need not be contiguous. When two decisions merge, one record absorbs the other, and every
citation of the absorbed number — in code and in docs — moves in the same change.

### Where each explanation goes

An ADR says why the model and the system are shaped as they are. What the model *is* belongs in the
[domain module docs](../domain/README.md), and why one line is written as it is belongs in a comment beside it; the
full table is in the [code conventions](../code-conventions.md#where-the-explanation-goes).

Code cites ADRs, never LEPs. A LEP is a proposal; once built, the decision it carried is written into an
ADR and the code points there.

Start a new record from [`adr000-template.md`](./adr000-template.md).

## Consequences

### Positive

- A reader learns the current decision from one record, without replaying a chain.
- Code cites a decision by number, and the number keeps meaning the same decision.

### Negative

- Rewriting in place means the log can be wrong in the same way the code can: it has to be updated in
  the same change as the code it describes, and review has to ask for it.
- Old reasoning is only as recoverable as git history, unless it was worth keeping as a rejected
  alternative.

---

[Index](./README.md) · [ADR002: System Design](./adr002-system-design.md) →
