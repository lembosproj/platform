---
title: Agents as Callers
status: implementable
authors:
  - '@craftsman-lembos'
owners:
  - '@craftsman-lembos'
project-areas:
  - craftsmen
creation-date: 2026-12-17
---

# LEP: Agents as Callers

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

An AI agent works on Lembos the way a person's script does: through the published API, for a person, and never with
more than that person may do. It reads what the person may read, and it proposes. It never applies anything itself. The
platform checks a proposal by the same rules as a person's change: the schema, the publish checks, the preview against
the live account, policy and approval. Then it carries it out as the durable workflow it already runs. So an agent's
work ends the same way whichever model, prompt or tool produced it. The proposal is the agent's; the outcome is the
platform's.

Most of this exists. The AI Agent Runner is a declared service account that can act only for a person, by token
exchange with that person's consent, with the intersection of both their authorities (ADR006). Changes are versions,
checked when published. Previews plan against the live account. Releases wait at gates and approvals (ADR015). Work
runs in Temporal and is retried safely (ADR007, ADR012). Refusals are keyed by field, and the schema lists every closed
set's values (ADR008, ADR009).

This LEP adds what an agent needs to use that well:

1. an MCP server, generated from the public GraphQL schema, served to MCP clients for the person signed in;
2. a **change set**: one reviewable, content-addressed proposal in place of a chain of separate commands;
3. agents as a fact policy can ask about, and the agent in the audit log beside the person;
4. one structured **next step** for every run that ended short;
5. **context** an agent can read cheaply: a summary of an entity's standing, and its **documentation**, as
   [ADR021](../../docs/architecture-decisions/adr021-documentation-from-team-repositories.md) reads it from the
   entity's repository;
6. **model access through execution targets,** for agents the platform hosts: the platform holds the model
   credentials and decides which agent may use which model, how much, and under which policy;
7. **an assistant in the Portal,** the first agent the platform hosts, with a person present at every turn: it
   explains and answers on the page in view, and drafts into the Portal's own sheets, which the person submits.

## Motivation

Much of the work around delivery is repetitive and well-specified: write a spec version for a new component, answer a
blueprint's inputs, release it along the path, find out why a run failed, react to drift. An agent could do much of it.
It is risky for four reasons, which this LEP answers one by one:

- **A model is not deterministic.** The same request can produce different actions. Lembos should make the result
  depend on the proposal and the platform's state, not on how the agent got to the proposal.
- **An agent can do too much.** It must never hold more authority than the person it acts for, and every change must
  say both who asked and which agent made it.
- **A chain of commands is hard to review.** Publishing a version, then releasing it, then approving the gate are
  separate acts today. A person should review an agent's change once, as one thing, with its preview beside it.
- **An agent guesses where it lacks context.** Rules it cannot read, it re-invents. Documentation it cannot see, it
  invents. The platform should answer with what it already computes, and give the agent the team's own documentation.

### Goals

- An agent signed in for a person reads anything that person may read, and proposes any change they may make, through
  tools generated from the public schema. A new operation becomes a tool without code written for it.
- Every change an agent proposes is checked by the same rules as a person's. There is no path only agents take.
- The same change set, approved against the same state, ends the same way. A change set made against versions that
  have since moved is refused as stale, never merged.
- The audit log says which agent made a change and for whom. A policy can require a person's approval for an agent's
  change, for example in production.
- A run that ended short says what one next step would do, and whether it needs a new approval, so an agent's retry is
  a decision the platform makes rather than a guess.
- An agent can read and search an entity's documentation (LEP 0002) through the same tools as everything else, each
  answer naming the commit it was read at.
- A person can ask the Portal about the page in view, and have a sheet drafted for them, without leaving it. What the
  assistant drafts is submitted by the person and checked by the server as if they had typed it. Home briefs them on
  what needs them today, and guides a new person or team through getting started.
- An agent the platform hosts reaches a model only through an execution target: it never holds a model's credential,
  and a group decides which models its agents may use and what they may spend.

### Non-Goals

- **Running models.** Lembos reaches models where they are served (a cloud's model service, or a model vendor's API);
  it does not serve a model itself. The first phases serve agents that run elsewhere: a developer's assistant, a
  team's pipeline, an agent framework. Agents the platform hosts come after, the Portal's assistant first, and the
  model access in section 8 is for them.
- **An agent with authority of its own.** An agent always acts for a person, never as a principal with its own roles.
- **An agent applying without the gates.** No operation lets an agent apply, release or tear down without the checks
  and approvals a person's change meets.
- **Documentation itself.** Where it comes from, how it is kept and how the Portal shows it is LEP 0002's. This LEP
  adds only the tools that read it.

## Proposal

### 1. An agent acts through the AI Agent Runner, for a person

An agent signs in as the person, through Identity, and the person consents to the AI Agent Runner acting for them, per
client, as the consent screen already records (`may_act`, ADR006). The MCP server exchanges the person's token for a
delegated one (RFC 8693). Its authority is the intersection of the person's and the account's, permissions and reach,
as every delegated request is today. Archiving or locking the person ends the agent's access within an access token's
life.

Two things change:

- **The audit log names the agent as well as the person.** ADR006 records a delegated change against the person. The
  token's `act` claim already names the acting account, and the entry keeps it beside the person: "by the AI Agent
  Runner, for Ana".
- **Agents have budgets.** ADR009 exempts declared accounts from rate limits, the agent runner included, because the
  platform's own machines must not be throttled. An agent is a person's tool, not the platform, so its requests count
  against limits of their own, sized per person.

### 2. An MCP server generated from the public schema

The tools are the public schema's operations, generated, never written by hand:

- **A query is a read tool,** and a mutation that only drafts or previews is a **propose** tool. A mutation that starts
  work, such as a release or an apply, is not a tool. That work starts only from an approved change set.
- **A tool's description is the operation's,** and each argument's description and accepted values come from the
  schema (`@acceptedValues`, enums). A closed set an agent may answer from is listed to it before it tries.
- **A tool is offered only if the person's token may call it.** The operation's required permission is known, so
  listing tools never offers what would be refused.
- **A refusal comes back as data:** the field it is about and the server's message, keyed as the Portal reads it. An
  agent corrects the field rather than retrying the whole call.

The server is served by the platform at its own address behind the gateway, so that the delegated token never leaves
it. An MCP client signs in with the authorization the MCP specification uses (OAuth 2.1 with PKCE), which Identity
already serves.

### 3. Change sets

A change set is one proposal: the drafts an agent made (a spec version, an input's answers, an environment version)
and what should happen to them (publish, then release along a path). It is what a person reviews and approves.

- **It is content-addressed.** Its digest covers what it changes and the versions it was made against. Approving it
  approves exactly that digest.
- **It is checked before anyone sees it:** each draft by its publish checks, each release by its previews and by
  policy, so the reviewer sees the plan, the policy's answers and the gates it will wait at.
- **It is refused as stale** if any version it was made against has moved by the time it is approved. The agent
  makes a new one against the new state. Nothing is merged.
- **It runs as one workflow** (ADR012): its steps in order, stopping at the first refusal, each step's outcome kept.
- **It is idempotent.** Proposing the same contents against the same versions twice returns the same change set.

A person can make and approve one too. It is a way to review several changes as one, not something only agents use.

### 4. Agents as a policy fact

ADR006 makes policies conditions on facts, never on identities. Whether a change came from an agent is a fact about
the request, read from the token, like the time of day. A policy rule can then say "an agent's change to production
needs a person's approval", and the release graph's gates enforce it as they enforce every other rule.

### 5. One next step for a run that ended short

A run that failed, was cancelled, was interrupted or drifted carries one structured next step: what it does, why, and
whether it needs a new approval. [LEP 0003](../0003-moving-an-environment/README.md) designs it for people; this LEP
uses it. An agent proposes the next step as a change set; a person sees the same step in the Portal.

### 6. Context: an entity's standing and its documentation

- **A standing summary.** One query answers what an entity is, who owns it, where it runs, whether it is up to date,
  its last runs and its open drift, from the derived state the API already computes. An agent reads one answer rather
  than many lists.
- **Documentation.** LEP 0002 reads an entity's documentation from its repository and keeps it pinned to a commit.
  The MCP server offers two tools over it: search, and read a page. Each answer names the entity, the page and the
  commit, so an agent cites what it read, and reads only what the person may.
- **The platform's own documentation.** lembos.dev publishes an `llms.txt` that points at the docs and the public
  schema, so an agent that has never seen Lembos can learn it.

### 7. Events

An agent reacts to the platform through the webhooks it already has (ADR020): drift found, a run failed, a release
waiting at a gate. The GraphQL subscriptions stay internal (ADR009).

### 8. Model access through execution targets

An agent the platform hosts needs a model, and a model needs a credential, a budget and rules. Lembos already has the
place for each: an execution target is what the platform authenticates to, it names a credential and holds no secret,
and a step is handed a short-lived credential for one purpose (ADR011). So model access is through targets:

- **A cloud target reaches its own vendor's models** with the credentials it already has: an AWS account its
  Bedrock models, an Azure subscription its Azure OpenAI deployments, a GCP project its Vertex AI models. A **model
  API target** is a new type for a vendor reached directly, holding its key as a credential like any other.
- **A hosted agent never holds the credential.** It calls models through the platform, which obtains the target's
  credential for that call, as a step does today. A leaked agent has nothing to leak.
- **The platform decides what each call may do:** which targets and models a group's agents may use, what they may
  spend per day or per run, and what policy says about the request (a model only in one region, say, or no
  production data to a model outside the organisation's own cloud). A refused call says why, as any refusal does.
- **Every call is recorded**: the agent, the person it acted for, the target, the model, the tokens and the cost. A
  group sees what its agents spent, as it sees its runs.

This is the same control people already have over where work runs, applied to where agents think.

### 9. The Portal's assistant

The Portal gains an assistant, as office suites have: a panel beside the page, which knows what the page shows. It is
an agent like any other in this LEP, hosted by the platform: it acts for the signed-in person through the AI Agent
Runner, reads through the same tools, and reaches its model through an execution target the organisation chose. A
person is present at every turn, which makes it the safe first use of hosted model access.

What it does, on the page in view:

- **Explains.** A failed run, from its transcript and its next step: why it failed and what the next step will do. A
  drift finding: what changed. Two versions: what differs, in words, beside the comparison
  ([LEP 0003](../0003-moving-an-environment/README.md)).
- **Answers.** About an entity, from its standing, its dependencies and its documentation (LEP 0002): where it runs,
  whether it is current, who owns it, how it is run.
- **Drafts.** It opens one of the Portal's own sheets with the fields filled in: a new spec version's inputs, a policy
  rule, a release path, a reason. The person reads it, changes what they want, and submits it, or closes it. The
  server checks what is submitted by the same rules as a sheet the person filled in, and the audit log records the
  person who submitted it, with the assistant named as the one that drafted it.

On **Home**, it does two more things, from what the Overview already shows:

- **A daily brief:** what needs the person today, in a few lines: approvals waiting on them, their runs that failed,
  drift on what they own, releases they started that are still under way. Each line links to its page, where the
  assistant on that page takes over.
- **A guide:** for a person or a team that is new, the next step to get going (connect a repository, register a first
  component, release it to the sandbox, set up their notifications), and for daily work, "how do I…" answered with
  the sheet already drafted. It reads lembos.dev's documentation through its `llms.txt`, and the team's own (LEP
  0002), and says which page it read.

It never submits a sheet, starts work or approves anything. That keeps its results deterministic the way the Portal
already is: whatever the model produced, what reaches the platform is a form a person submitted and the server checked.

What it sees is what the person may read, through their token. It never sees a secret's value: the API serves
references to secrets, never their values, so neither a page nor the assistant has one to see.

## Design Details

### Tools from the schema

| Schema | Tool | Offered when |
| --- | --- | --- |
| A query | read | the token holds its permission |
| A mutation that drafts, previews or proposes a change set | propose | the token holds its permission |
| A mutation that starts work, approves or applies | none | never: it runs from an approved change set |
| A field's description, `@acceptedValues`, an enum | the tool's and argument's description | always |

Which mutations start work is decided per operation in the schema, with an attribute beside `[RequiresPermission]`, so
the line between proposing and acting is written where the operation is, and a guard test fails on a mutation that
says neither.

### The change set

A Delivery aggregate, versioned by its digest rather than edited:

- **Items:** each a draft (by its version's id) and an intent (publish, release along a named path).
- **Base:** the version each item was drafted against, and the release graph it would run on.
- **States:** drafted, checked (each item's checks, previews and policy answers kept), approved, running, done,
  refused, or stale.
- **Approval:** by a person who may approve each of its items, never by the agent's own token. An approval names the
  digest.

The previews it shows are the previews the platform already runs. A change set holds their outcomes and links to them,
and runs no second kind of plan.

### The assistant's drafts

A sheet already binds its fields to a command's input (ADR017). A draft is that input, filled in: the assistant
returns the command's name and a partial input, and the Portal opens the command's sheet with those values, through
the same dialog route a link to the sheet uses. The sheet does not know who filled it. A draft for a command the
person may not call is never offered, because the tool that drafts it is not offered either.

### What changes in the decisions in force

- ADR006: the audit entry keeps the acting account; agents get budgets; "came from an agent" is a policy fact.
- ADR009: the MCP server is a second published surface generated from the first, never written beside it.
- ADR012 and ADR015: a change set runs as one workflow and reaches the release graph as a release does.
- ADR017: a page offers the assistant's panel, and a sheet can open with a draft's values.
- ADR011: a model API is a target type; a cloud target's model service is reached with its existing credential; a
  model call is a use of a credential with a purpose of its own, like a step's.

## Release Plan

Each phase is useful on its own, and none changes how a person's change is checked.

1. **Read.** The MCP server with read tools only, signed in as the person through the AI Agent Runner, with the agent
   in the audit log, agent budgets, and the standing summary. lembos.dev's `llms.txt`.
2. **Documentation tools.** Search and read over LEP 0002's snapshots, once it is built.
3. **Propose.** Propose tools, change sets, the policy fact, and one next step for a run that ended short.
4. **The Portal's assistant** (section 9), with model access through execution targets (section 8): the first agent
   the platform hosts, with a person present at every turn.
5. **Home:** the daily brief and the guide for onboarding and daily work, on the page assistant of phase 4.
6. **Run.** Agents run by the platform on the AI Agent Runner, started by an event, such as drift found leading to a
   proposed fix, with model access through execution targets (section 8). Its design for hosting, scheduling and
   isolating an agent's process is a LEP of its own; the model access is designed here.

All of it is additive to the public schema, so it lands in minor releases. A change set's states are new data, with a
migration of its own.

## Dependencies

- ADR006 (delegation, the AI Agent Runner, the audit log), ADR009 (the published schema, rate limits), ADR011
  (targets and credentials), ADR012 (workflows), ADR015 (releases and gates), ADR018 (sources and checks), ADR020
  (webhooks).
- LEP 0002 (documentation for catalog entities), for the documentation tools.
- LEP 0003 (moving an environment), whose one next step for a run that ended short is the one section 5 uses. It is
  designed for people there first.
- The MCP specification's authorization, which Identity's OAuth 2.1 and PKCE support already covers.

## Alternatives

- **Tools written by hand for chosen tasks.** Fewer and easier for a model to pick from, but they drift from the schema
  and every new operation waits for one. Rejected as the base; curated task tools could be added on top of the
  generated ones later, each built from them.
- **Agents as service accounts with roles of their own.** Simpler to issue, but no person answers for what the agent
  does, and its authority does not follow the person's. ADR006's delegation already answers both.
- **The CLI as a local MCP server, signed in as the person.** The quickest to build, through the device flow `lembos-cli`
  already has. But the agent's calls are then the person's own: the audit log cannot tell them apart, and no policy can
  ask whether an agent made a change. Kept as a fallback for tools that cannot do OAuth.
- **No MCP: agents call GraphQL directly.** Works today, and a capable agent can read the schema. MCP adds discovery,
  per-tool descriptions and sign-in that the clients already support, at little cost because the tools are generated.
- **Approving each command an agent sends.** Keeps today's commands, but a person approves many small things without
  seeing them together, and nothing stops a chain from being half done. The change set is one decision over the whole.
- **Agents hold their own model keys.** Simplest for whoever runs an agent, but each key is a secret outside the
  platform, spending has no owner, and no policy sees what an agent sends a model. Kept for agents that run
  elsewhere, which the platform does not host; for hosted agents the target is the only way.
