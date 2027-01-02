---
id: adr-006
title: "ADR006: Three-Layer Authorization"
# prettier-ignore
description: Architecture Decision Record (ADR) for splitting authorization into flat RBAC permissions, ownership-based reach through the Group hierarchy, and policy conditions.
---

## Context

A control plane that deploys software answers three different authorization questions.

**"May this principal do this type of thing at all?"** is asked on every request, and also in
reverse: a list screen needs "which components may Alice edit" answered over thousands of rows. It
has to be cheap and invertible.

**"Does this principal have anything to do with this entity?"** is what flat permissions cannot
reach. Limiting production access to a few people while everyone can create development environments
is a core expectation, and a platform-wide grant cannot express it.

**"Given this intent, right now, is it allowed?"** depends on facts unrelated to identity: the target
stage, whether the artifact is signed, how many people approved, what time it is.

Collapsing these into one mechanism fails whichever one is chosen. Answering them all with policy
makes the reverse lookup a full policy sweep per row, and leaves the JWT claims
[ADR007](./adr007-execution-and-synchronization.md) syncs into Identity carrying half an answer: a
claim can say "may deploy", not "but only component X". Answering them all with RBAC means encoding
time windows and approval counts as roles.

There is also a fact worth using: every owned aggregate carries an `OwnerId` that names the accountable Group,
and Groups form a hierarchy. Accountability is already
modelled.

---

## Decision

Authorization is three layers, evaluated in order.

| Layer          | Question                                          | Mechanism                       |
|----------------|---------------------------------------------------|---------------------------------|
| **Permission** | May this principal do this class of thing at all? | `Permission` claims             |
| **Ownership**  | Does this principal reach this specific entity?   | `OwnerId` + Group ancestor walk |
| **Policy**     | Given this intent, is it allowed right now?       | `Policy` rules over facts       |

A command handler checks the claim, then reach, then policy.

### Permission: flat RBAC, carried as claims

`Lembos.Core.Authorization.Permission` is a closed set in a framework-free assembly, synced to
Identity as JWT claims. Because a permission is a plain capability, "what can Alice do" is a claim
read and "which things may Alice edit" is a group-membership query. Both are cheap and invertible.

A token's claims are a copy taken when it was issued, so neither side acts on that copy alone. The API
introspects every token at Identity, which answers from the account's roles as they are now, so a role given
or taken away reaches the API as soon as Identity holds it — at most one introspection cache lifetime later
for a token already in use. The Portal shows each action by the permissions of the session's current token,
not the one the person signed in with, and renews that token once the sync confirms Identity holds a change
to the person or to a role they hold (ADR007): the screen and the API change together, and a profile edit
renews nothing. While Identity has not taken a change, the person's and the role's pages say so — what
they grant then is still what it was.

### Ownership: reach, inheriting downward

`OwnershipAuthority.Reaches` returns true when any group the principal belongs to appears in the
owning group's ancestor chain, including the owning group itself.

Authority inherits **downward**. A member of `engineering` reaches entities owned by
`engineering/payments`; a member of `payments` reaches nothing owned by `engineering`. That follows
how accountability works, and the opposite direction would mean adding one person to one leaf team
granted them the whole organization.

Sibling groups reach nothing of each other's, because reach is tested against the owner's ancestor
chain rather than against shared ancestry.

It is a static class rather than an injectable service: a pure function of its arguments with nothing
to substitute. It takes already-resolved data rather than a repository, so the Application layer
walks the hierarchy and passes the chain in.

### Reach governs writes; reads are platform-wide

A principal holding a `:read` permission reads every row of that type. Reach is consulted when something is
changed, never when it is listed or opened.

A developer portal exists so that people can find what exists and who owns it: the dependency graph, the
release path a component walks, the environments it may land in, the policy that holds it. Nearly every
one of those is owned by somebody else. Environments in particular are owned by a platform group and reached
by admission (below), so a reach-limited read would hide from a developer the very places their service
runs. Cross-references would resolve to nothing — a component whose owner, system and blueprint a reader
does not reach renders with three gaps — and a deep link to anything outside one's subtree would open on a
refusal. Each of those is a screen that misrepresents the platform (ADR017), and together they turn the
catalogue into a set of private lists.

What *is* sensitive is handled by the two layers that suit it. Secret material is never read through the
API at all: a credential's ciphertext stays in its aggregate, and a read model carries at most a hint an
operator would recognise. Whether a class of thing is visible at all is the permission layer's question —
an installation that does not want contributors seeing its execution targets withholds
`infrastructure:execution-targets:read` from the role, which is a role edit rather than a code change.
Reach-limited reads would be a third mechanism answering the first layer's question, more expensively, and
against the direction the catalogue is for.

Two commands change something without asking for reach, each under a permission of its own. Quarantining an artifact
cannot wait for somebody who reaches its owner, and a pipeline that says its repository was pushed to
(`catalog:documentation:refresh`, held by the Maintainer role) asks for documentation to be read again for every team
that repository serves, which changes none of it ([ADR021](./adr021-documentation-from-team-repositories.md)).

A deployment that genuinely needs teams not to see each other's work is a tenancy question, not a reach
one, and is deferred as such (LEP0001).

### Reaching an environment is admission, not ownership

Ownership answers reach for things a group possesses. That is the wrong question for an
`Environment`, and asking it anyway makes a team creating a dedicated environment appear to own a
cluster the platform has to supply.

Environments and their versions are owned by a platform Group. What a developer has to an environment
is **admission**: a `PlacementRule` matching their business domain, system, component, or group
against that environment and its slots.

The two questions then separate. *May I edit this environment* is ownership, and the answer is
usually no. *May my service run here* is a placement question with its own rule and its own audit
entry.

A third question separates from both. *Where does my service want to run, and in how many slots* is
**intent**, it belongs to the developer, and it is stated on their own `InstanceSpecVersion`
([ADR005](./adr005-delivery-model.md)). Intent is not a grant: a version
may name production and be refused, and the refusal carries the name of the rule that made it. Held
on the platform's rule instead, every change to a workload's multiplicity would be a platform edit —
which reads as authorization and is not, since the rule had already admitted the workload.

Admission is enforced where an instance is created rather than only reported by a query. A rule
rendered and not enforced tells a reader the platform is guarding something it is not, which is worse
than no rule. And admission is not left to an approval to imply: approvals answer *should this act
happen now*, per act and per approver, while residency, tenancy and capacity are standing facts a
machine checks. A guardrail that depends on somebody being asked is not a guardrail.

That is what lets the expectation above be one rule rather than one environment per team: a
permissive rule admitting any workload below production, and narrower rules naming who reaches
production. Neither is a grant to a person, and neither needs editing when somebody joins or leaves.

An environment whose admission was expressed as ownership would make "who may deploy to staging" a
question about group membership, so widening it would mean handing out edit rights on the
environment.

### Policy: conditions on facts, never identities

**Every type of `PolicyRule` enforces this in its constructor.** A value it compares — a comparison's value, each of
a set's values, a pattern — may not be an entity id, and may not be an entity reference of any type.

Without that rule, a policy store becomes an ACL. "Only these five people may deploy to prod" is a
list of principals; stored as a policy rule it is an access-control list living in the governance
aggregate, with governance's lifecycle and audit semantics. Once such rules exist, "what may Alice
touch?" can only be answered by evaluating every policy, and the claim layer carries half an answer.

The supported way to express that intent is an **approval requirement** the identity layers satisfy: a
number of distinct people (one to five) and a **scope** that says where they come from, relative to the work. The
scope is one of two:

| Scope                 | Who may agree                                                                   |
|-----------------------|---------------------------------------------------------------------------------|
| `OwningGroupAndAbove` | Members of the group that owns the work, or of any group above it. The default. |
| `OwningGroup`         | Members of the group that owns the work, and nobody above it.                   |

Within the scope, only people holding `automation:workflows:approve` agree, for a plan and for a release alike. The
person who asked for the work never agrees to it. The policy states the requirement. Group membership decides who is in
the scope, and RBAC decides which of them may agree. Neither layer has to know the policy exists, and the policy never
needs editing when someone joins or leaves.

**A scope, not a permission.** Roles are global: a person holds a role across the platform, not in one team. So a
permission alone cannot say "this team's people". A requirement that named a permission could only choose which role
agrees, never whose work it is. Group membership says whose work it is, so the scope is drawn from the group that owns
the work. The approve permission is still asked within the scope, so a Viewer in the team never approves production
work.

**Each policy is agreed to on its own.** A step holds one requirement per policy that asks for people; where one
policy has several verdicts at the step, its requirement is the largest count among them. A person decides each policy
they may on its own, and sends their decisions together (`decideWorkflowStep`, `decideDestination`), so no single
press decides anything. The step passes once every policy has enough distinct people from its scope. A rejection for
any one policy rejects the work and cancels the steps after it, and the agreements sent with it are not recorded. So
the people who agree to a rule answer for that rule: tearing down a resource in production asks under
`production-teardown-guard` and `resource-teardown-guard`, and an approval given for one says nothing about the other.

An approval is not a fact a rule compares. It is unknown until somebody approves, so a rule reading it would
refuse every intent before anyone could; it is what an instance step group owes, recorded by its `policy` step and
counted on the same step as approvals arrive. The requester's own approval never counts, and the step tells the
requester, and anyone else who may not approve, why not (`cannotApproveBecause`).

Where too few people could ever meet a policy's requirement, the step still waits, and says so for that policy. The
people it is put to are told who could give it; where there is nobody, whoever asked and the nearest holders of
`automation:workflows:write` are told that nobody else can approve it. The requirement is not lowered: an approval only
the requester could give is a gap in who holds what, and the fix is to give somebody in the scope the permission.

Naming *what* a policy governs is `PolicyScope`'s job. Scope may name entities; rules may not. Entity
references are rejected in rule values even when they are not principals, so scoping has one
mechanism rather than two that could disagree.

### Where policy is evaluated

A policy version has **conditions** and **rules**. Conditions select the intents it applies to
(`environment.stage = prod`, `instance.operation = destroy`, `instance.type = resource`); rules state what an
intent it applies to must satisfy. A version whose conditions do not hold says nothing at all, so "production
only" is a condition rather than a rule every other intent violates. It may also carry an approval
requirement, owed whenever it applies and its rules pass — or warn.

Every phase is evaluated, on the server, from facts the server gathers:

| Phase            | Where                                                                                                                                                                    |
|------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `OnPlan`         | After each plan: an instance step group's `policy` step.                                                                                                                 |
| `BeforeDeploy`   | When a person asks for an apply, once for all its instances; then after each plan, beside on-plan, at the `policy` step of a provision, a release's deploy or a preview. |
| `BeforeTeardown` | When a person asks for a teardown or a drain, once for all its instances; then after each destroy plan, beside on-plan, at a teardown's `policy` step.                   |
| `OnRelease`      | When a release enters an environment: the `policy` step of the environment's entry gate, per subject it would deploy.                                                    |

At request, a blocking before-deploy or before-teardown verdict refuses the request, and nothing is recorded. At planning, the
group's `policy` step records each verdict, pinned to the policy version that produced it, and the approvals the group
owes, and waits there for them, so a before-deploy or before-teardown approval is given on the plan it agrees to. The
Orchestrator judges the plan from its own facts. The execution plane reports the plan and supplies no verdicts: work
that recorded what it was handed would be governed by whoever planned it.
At promotion, a blocking verdict refuses the stop, and an approval requirement holds the promotion at that step until
each policy that asks for people has enough of them from its scope, as at a plan. On-release policy is the only
thing that holds a promotion: a release path carries no conditions of its own ([ADR015](./adr015-releases.md)).

A policy whose conditions or rules cannot be decided, because a fact it reads was not supplied, blocks in
every enforcement mode: an unevaluated guardrail is not a passed one. The facts include `instance.operation`,
`instance.type` and `instance.tool`.

**What a policy asks can be read before every fact is known** (`Policy.AsksOf`), for a version's release path, which
is read before a release carries the build its rules may read ([ADR015](./adr015-releases.md)). It is the evaluation
itself, with the facts still to come named: a rule or condition on one of them is not decided but returned, as a check
made once the fact is known or a condition the policy applies under, and a check that fails is answered as the version
answers a violation. Every other rule is decided as at the gate, so a rule on a fact that never comes is undecided
there too. With nothing to come it is the evaluation, so the two cannot disagree.

**Nothing is held because of where it runs except by policy.** The seeded guards are policies: a production
apply owes one approval (`production-release-guard`), a production teardown two
(`production-teardown-guard`), and any resource teardown one (`resource-teardown-guard`), because data goes
with it. Each takes the default scope. Changing who agrees to what is publishing a policy version, not a code change.

**A promotion approval is not a plan approval** ([ADR015](./adr015-releases.md)). Agreeing to a promotion agrees
that a release may go to a stop, before any plan exists; the release step groups behind it owe what their policies
ask, and are approved on their plans. Counting the promotion's approval towards them would let a production change
through on an approval given to a plan nobody had seen.

### Principals, not users

Every layer says *principal*, not *user*. `Principal` is the audit and authority supertype; `User`
and `ServiceAccount` are its two types. A machine holds roles and is measured by the same three
layers a person is.

These differences are deliberate:

- **Groups belong to people.** Group membership is how humans are organised and how reach is
  inherited. A service account is never a member of one; it is granted reach over named group
  subtrees, the way an app is installed on selected repositories rather than added to the org chart —
  or over the whole organisation, the way an app is installed on all of them, groups created later
  included. Membership moves when a team is reorganised; a grant does not. The platform's own
  background machines — the Execution Agent, the Drift Reconciler and the AI Agent Runner — are created
  reaching the whole organisation: they act on work a person with reach already asked for, so narrowing
  them by default protected nothing and left a fresh installation unable to run anything. An operator
  holding `organization:service-accounts:manage` narrows one to named subtrees — one worker per tribe, a
  production-only worker — and the narrowing survives restarts, because the default is applied only when
  the account is created.
- **A team may own a machine.** Two types of service account exist. The ones the platform declares are
  reconciled from code and configuration on every start — name, roles, delegation rule and the public half of a
  key — and are retired by removing the declaration; at runtime only their reach changes. The other type a team
  creates, under `organization:service-accounts:manage`, for a CI system or an integration: it is owned by a group,
  reaches that group's subtree from the start, and holds only the roles a person could. Archiving an owned account
  revokes what it holds.
- **No machine holds a shared secret.** Every machine proves itself as a GitHub App does: a token request carries a
  short-lived assertion signed with a private key (RFC 7523, `private_key_jwt`), and Identity holds only public halves.
  A captured assertion is good for minutes rather than until a rotation. Client secrets remain only for the Portal and
  the Orchestrator, which are web clients signing people in rather than machines holding roles. How a key is minted,
  handed over and rotated is in the [Organization behaviors](../domain/organization/behaviors.md#a-machine-acts-on-the-platform).
- **A client is budgeted at the token endpoint**, per address and per named client, so neither a guessing run from one
  place nor one spread across addresses goes unbounded. A refresh, a code exchange or a token exchange spends those
  budgets only when it fails, because every Portal session, and every person's AI tool, redeems through one client from
  a few addresses, and what such a grant can guess at is the client's secret. The budgets are in [Rate limits](../platform-configuration.md#rate-limits).
- **A person reaches the API from a tool as themselves.** Every installation registers a public client for it,
  `lembos-cli`, with the device flow (RFC 8628) and refresh tokens: the tool shows a code, the person signs in at
  `/connect/verify` in a browser, second factor included, approves the client by name, and the tool receives a token
  that is the person's, with their permissions and their reach. Nothing the tool holds is a secret of the platform's
  or a password, and what it does is audited as the person. The token endpoint checks the person again on every
  refresh, so archiving or locking them ends the tool's access within an access token's life; a refresh token lasts
  seven days. Its calls are a person's script to the API's rate limits (ADR009), not the Portal's. A service account
  stays the way a machine acts, because a pipeline should not act as whoever last signed it in. Pinned by
  `TokenEndpointTests`: the client starts a device sign-in, and a browser that is not signed in is sent to sign in
  before it can approve one.
- **One client asks for every token.** The Worker, the Portal, the MCP server and a team's pipeline program all go through
  `Lembos.Identity.Client`, so what Identity requires of a request is met in one place, and a service account's token
  is shared by every call it makes. It is not published as a package: a team's own system signs the documented
  assertion with any JWT library.
- **Delegation intersects, never substitutes.** When a machine acts for a person, the resulting
  authority is the intersection of both, permissions and reach. A compromised integration acting for
  an administrator does not become one. Identity computes the permission half at issue time, so a
  resource server reads an already-narrowed permission set. Reach is the Orchestrator's own data, so it
  answers that half itself: the token's `act` claim (RFC 8693, `LembosClaims.Actor`) names the acting
  account, and a delegated request has to be reached by both the person and that account (pinned by
  `OwnershipReachTests`, and by `DelegationTests` that a real token names the account). The person's side of it is
  consent, per person and per client: the grant is an OpenIddict permanent authorization — the row the consent screen
  writes — issued into the person's token as `may_act`, and the exchange is refused unless the subject token names the
  client asking and the grant still stands. Withdrawing a grant also revokes the tokens issued under it, so the
  Orchestrator refuses them once its introspection cache lets go, within half a minute by default
  (`DelegationGrantsTests`, `DelegationTests`).
- **An AI agent reads, for a person.** An agent acts through the AI Agent Runner, which has no authority alone and holds
  Viewer, so an agent reads what its person reads and changes nothing, even for an administrator
  (`MachineRoleReachTests`). If its role could write, an agent's change would take effect at once, before anybody looked
  at it. A person's own notification settings are changed under a read permission, so an account acting for somebody is
  refused every command that only a read permission guards (`PermissionBehavior`). An audit entry names the acting
  account beside the person, so a change made for somebody is never read as their own, and an agent's requests have
  limits of their own (ADR009).
- **A person's AI tool signs in as them, and its token is good at the MCP server alone.** Every installation that
  publishes an MCP server registers one public client for all AI tools, `lembos-mcp`, with the authorization code flow
  and PKCE. Its token names the MCP server as its only API, so the Orchestrator refuses it: a token taken from a tool's
  files reaches nothing but the same read tools. The MCP server exchanges it, and the delegated token never leaves the
  platform. The consent screen names the AI Agent Runner and the address the person is sent back to. It is shown
  at every sign-in: all tools are one client, so an answer remembered for one would let in another that nobody was asked
  about. Withdrawing the AI Agent Runner on the account page signs every tool out, and agreeing to a new one does not
  bring an old one back (`DelegationGrantsTests`). As with `lembos-cli`, a tool stays signed in when the person signs out
  of the browser, and "sign out everywhere else" ends it.
- **A tool on the person's own machine works at once; a hosted one waits for the operator.** The addresses a sign-in may
  return to are fixed. The loopback ones are registered everywhere, since only a program on that machine receives them.
  A hosted tool's address belongs to another company, which then reads the platform for whoever agrees, so an operator
  adds it ([AI tools](../platform-configuration.md#ai-tools)). Pinned by `McpClientTests`.
- **What the platform does itself is under permissions of its own.** Driving a workflow's steps, obtaining a secret
  for one purpose, recording what a check answered, sweeping what retention has made due — a person doing any of these
  would be a defect, not a decision. So these permissions are a set apart, in the `internal` scope
  (`InternalPermissionNames`). They are not in the catalog a role is built from, so a role somebody makes cannot grant
  one. A built-in machine role holds the internal permissions of its uses and public reads, never a public write; where
  a person does the same act through a public operation, the machine has an internal twin of it. Each use that yields
  a secret has a permission of its own, so which secrets a machine can obtain is which of these its role holds
  (ADR018). The Agent Runner is the exception: it acts as a person, by delegation, and holds a person's role, Viewer.
  A role that grants an internal permission is machine-only, so Administrator is every permission *a person may hold*.
  The Orchestrator refuses to give a person such a role, and Identity withholds every internal value from every person's
  token whatever their roles.
- **The platform's own machines have a listener of their own.** The Orchestrator serves its internal schema on an
  internal listener that nothing publishes (ADR009), and serves it to the platform's declared machines and nobody
  else; a token naming one of them is refused on the public schema. Two guards, each holding without the other: by
  listener, told by the port a connection arrived on; by caller, told by the token's subject
  (`BuiltInServiceAccounts.IsInternal`, enforced by the policies on each endpoint). So a leaked machine key mints a
  token that is worth nothing from wherever the published origins reach, and a person's token never meets an
  internal operation, even where the network would carry it. The Agent Runner's exchanged token names its person and
  is served where they are; a team's machine is not declared, and is served the public schema like the person who
  made it.

There is one bypass, and it is not a claim. The platform's own seeded principal carries
`HasUnboundedReach`, because reach derives from group membership and the platform belongs to no
group. It does not bypass permissions: it holds the administrator role explicitly, so "what may the
platform do" is answerable and a permission can be taken away from it. Organisation-wide reach is checked
the same way, and is not a second bypass: it is a grant on a named account, audited when given and taken,
and revocable — the bypass is none of those, and refuses to be granted or narrowed.

### Signing in is not a fourth layer

The rules below decide how a person or a client signs in. They ask nothing of permission, ownership or policy, and the
token issued afterwards carries the claims it would have carried anyway.

**An administrator needs a second factor.** Holding Administrator is holding every permission a person may hold, so
outside Development its password does not sign in alone (`platform:userManagement:secondFactor:requiredForAdministrators`;
see [A second factor for administrators](../platform-configuration.md#a-second-factor-for-administrators)). A provider
linked to a locally managed account is a second way in, not a second factor, so it is held the same way. A passkey
satisfies the rule alone; an account a directory owns is held to its provider's second factor instead.

**A browser is the session.** Single sign-on means every application in a browser signs in through the one Identity
cookie, so signing one application out would let it straight back in. Each sign-in is recorded as a browser session,
and signing a browser out ends that session and revokes exactly what its applications hold. Signing out everywhere else
ends every other browser and revokes every token not issued to this one. Permanent authorizations stay, because they
are also the record of a person's consent for an agent.

**Temporal's web UI is admitted by role.** The UI authenticates and never authorizes, so whoever it lets in can read
every workflow's inputs and terminate any of them. Identity therefore refuses its authorization, before a code is
issued, to anyone without the Administrator role (`RequiredRole`). It is the one client that redeems codes without
PKCE, because the UI sends no code challenge, so PKCE is required per client rather than server-wide, and a
registration that opts out of it without a secret is refused.

### The dividing line

> **If the answer is a list of principals, it belongs in RBAC or ownership. If it is a condition on
> facts, it belongs in policy.**

### Rejected alternatives

- **Approvals pooled per permission** — one requirement per permission, the largest count any policy asked for, and
  each approval counted towards every permission its giver held. One approval then answered for every rule at once, so
  nobody answered for a rule in particular, and a policy could say which role agrees but never whose work it is.
- **Membership alone, without a permission** — anybody in the owning group could agree, so a Viewer in the team could
  approve production work.
- **A requirement naming principals** — a list of people is an access-control list in the governance aggregate
  (above), and it needs editing whenever somebody joins or leaves.

### Relation to other decisions

`OwnershipAuthority` is a domain service in the sense [ADR003](./adr003-domain-modeling.md) defines:
stateless, repository-free, and given an already-resolved ancestor chain, because the reach question
spans Organization and every owned aggregate. The field it reads is `OwnedEntity.OwnerId`, which
every owned aggregate already carried.

---

## Consequences

### Positive

- Each question is answered by the mechanism suited to it.
- Reverse lookups stay cheap, so list filtering stays a simple query.
- The Group hierarchy carries real meaning, using data the model already holds.
- Reads are platform-wide, so the catalogue shows every owner, system and environment a service touches.
- Governance cannot become the ACL store, because the constructor refuses.
- An approval comes from the people whose work it is, and each policy's approvers answer for that policy. One
  permission, `automation:workflows:approve`, is asked for agreeing to plans and releases alike.
- A role given or taken away reaches the API within one introspection cache lifetime, and the Portal's screen changes
  with it.
- No machine holds a shared secret, and a declared machine's key is worth nothing outside the network the platform
  runs in: its token is refused on every listener that is published.
- A role granted within one subtree would fit into the reach layer without disturbing the other two
  ([LEP 0001](../../leps/0001-deferred-capability-register/README.md)).

### Negative

- Three layers to reason about, and a reviewer has to know which one a rule belongs in. The dividing
  line above is the whole of the guidance.
- Ownership reach depends on the Application layer walking the ancestor chain correctly.
  `OwnershipAuthority` asserts the chain includes the owning group, which turns the likeliest mistake
  into a loud error, but it cannot verify the rest of the chain.
- Downward inheritance makes a large parent group a broad grant. That is intended, but it makes group
  structure a security decision rather than an organizational one.
- Expressing "exactly these people" has no first-class home. It has to be a narrow owning group,
  which is right and not always obvious.
- Nothing structurally prevents a policy author approximating an ACL through a very specific scope.
  The invariant blocks identities in rules; scope naming entities is legitimate, so judgement is
  still required.
- Work that two policies ask people for is agreed to twice, once for each policy, even where the same people could
  answer both.
- The audit trail names the AI Agent Runner, not which tool was behind it. Every agent acts through that one account, so
  two agents of one person are told apart only by when they asked.

---

← [ADR005: The Delivery Model](./adr005-delivery-model.md) · [Index](./README.md) · [ADR007: Execution and Cross-Service Synchronization](./adr007-execution-and-synchronization.md) →
