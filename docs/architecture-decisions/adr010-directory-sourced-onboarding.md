---
id: adr-010
title: "ADR010: Directory-Sourced Onboarding"
# prettier-ignore
description: Architecture Decision Record (ADR) for where the platform learns who its people are — an external directory reconciled on a schedule and asked again at every sign-in through it, with deprovisioning guarded against an implausible snapshot.
---

## Context

[ADR002](./adr002-system-design.md) settles which services exist and
[ADR007](./adr007-execution-and-synchronization.md) settles how work moves between them. Neither
answers how a person comes to exist in the platform at all.

There are three candidate answers.

**Self-service.** Someone signs in through an external provider and an account is created if their
claims match a rule. Cheapest to build, and strictly additive: a mechanism that provisions on arrival
can never notice a departure, because nobody arrives to announce they have left.

**Invitation only.** An administrator names each person. Correct and auditable, and it does not scale
— joiners and leavers are already tracked somewhere else, and asking an administrator to mirror that
by hand guarantees the mirror drifts.

**Directory-sourced.** The platform reads an external directory that already knows who works here.
The organisation answers the membership question once, where it was already being answered.

Which applies is not fixed. An organisation of five people with no directory needs invitations, and
the same platform deployed against Entra should not let anyone invite anybody.

## Decision

**A person exists because an external directory lists them, or because an administrator invited them,
and one configured mode decides which.** Nobody creates their own account by matching a rule: a sign-in with no
account is refused in both modes, except where the directory's own provider says, at that sign-in, that the person is
a member — and then the directory has answered, not the claim.

### The mode is one setting, shared by every process

`UserManagement:Mode` is `SelfManaged` or `DirectorySourced`, supplied by the app host to the
Orchestrator, the Portal, Identity, and the platform Worker.

One value rather than four, because the mode decides **where write authority lives**, and in
directory-sourced mode that is neither service. If the processes disagree, the Portal renders an edit
form, the Orchestrator accepts the command, and the sync overwrites the result on its next pass. The
user's change is not rejected — it succeeds and then silently reverts, leaving two legitimate writes
in the audit trail and nothing to say which was wrong.

`SelfManaged` is the default, because it needs no external system. Defaulting the other way would
leave a fresh installation refusing every invitation while nothing provisioned anybody.

|                               | SelfManaged                    | DirectorySourced                             |
|-------------------------------|--------------------------------|----------------------------------------------|
| Who may exist                 | whoever is invited             | whoever the directory lists                  |
| Name and email                | the Orchestrator owns them     | the directory owns them; both services cache |
| Invitation                    | the onboarding path            | refused — membership is the invitation       |
| Local password                | permitted                      | refused                                      |
| Unlinking the directory login | n/a                            | refused                                      |
| First role                    | the default role               | the default role, beside what bindings give  |
| Departure                     | an administrator archives them | refused at sign-in; the next sync archives   |

### Membership is read as a full snapshot

The sync reads everyone the directory currently considers a member, never a delta. A delta feed
reports only the people it remembered to mention, and the one it forgets is the leaver whose access
should have been removed.

Which directory is authoritative is an organisational answer that changes, so the Workflow is
ignorant of the source and a move is an adapter rather than a rewrite.

### The external login is the mapping

A directory member is matched to an account through ASP.NET Identity's `AspNetUserLogins` table —
`(LoginProvider, ProviderKey)`, where the provider key is the directory's own stable identifier.
Nothing new is stored and nothing is derived.

That makes the sync idempotent and non-duplicating: anyone who has signed in through the same
provider already has that row, so the first sync matches them rather than creating a second account.

### The directory is read through a sign-in provider

People sign in through providers listed under `platform:integrations:signIn`, each keyed by the name its
accounts' logins record and typed as one of the well-known providers or `Generic`. A type is a way of
configuring rather than a client of its own: every type but GitHub is OpenID Connect discovered from an
issuer, and the type spells that issuer from what an operator has to hand — a tenant id, an org URL, a
realm. GitHub speaks only OAuth and goes through OpenIddict's web provider for it. Identity resolves the
types, so the app host and the chart pass an entry along as written rather than each knowing the rules.

`platform:directory:provider` names one of those entries, and the entry's type decides which directory is
read. One value rather than two, because the mapping above holds only when the directory's identifier and
the sign-in's provider key are the same provider's ids. Each type therefore links people by the claim its
directory lists them by:

| Type   | Directory lists people by | Sign-in links them by                                      | The group, named by |
|--------|---------------------------|------------------------------------------------------------|---------------------|
| GitHub | the numeric user id       | the same id, from GitHub's user endpoint                   | organisation login  |
| GitLab | the numeric user id       | `sub`, which is that id                                    | full path           |
| Entra  | the object id             | `oid`, because Entra's `sub` differs for every application | object id           |
| Okta   | the user id               | `sub`, which is that id                                    | name                |
| Others | no directory              | `sub`, unless the entry names another claim                | —                   |

A type with no directory can still sign people in; naming one as the directory provider is refused at
startup, since it would provision nobody and archive everyone. A group is named as that provider's sign-in names it —
Okta's by name, which is what its groups claim carries, though its API reads by id — because the sign-in is asked the
same question the read answers.

### Each directory is pulled, a group at a time

Every directory is read by the Worker over outbound HTTPS, as a full snapshot: Lembos usually runs inside a
private network, which a directory's cloud cannot call into, so nothing waits for a push. GitHub reads the
organisations named by `platform:directory:group`; GitLab, Entra and Okta each read the one group it names — its
effective members, nested and inherited ones included. Where the directory's address is the sign-in's (GitLab's
instance, Okta's org), the Worker is given the sign-in entry's own, so the two cannot name different instances. A
role binding names a group the same way the roster does.

**The Worker holds no directory secret.** The directory is read with an installation credential the contract names,
`platform:directory:credential`, of the provider's type: a GitHub App installed with read access to members, an Entra
app — its own registration, granted Graph's `GroupMember.Read.All` and `User.Read.All`, apart from the client people
sign in with — or a `GitLabToken` (`read_api`), with its instance's URL unless that is gitlab.com, or an `OktaToken`
with its organisation's. Each read asks the Orchestrator's broker for a token narrowed to reading members (ADR018): per
organisation for GitHub, a Graph token for Entra.

**Every read is recorded.** What it found — read whole, refused, or unreachable — and how many people it listed is
recorded on that credential, whose page shows it; a failure raises a failed check for those who may change the
credential (ADR019). The same outcome is told to Identity, so somebody refused at sign-in for having no account is told
whether one is on its way or the directory has stopped being read. A refused token, or a 401 or 403 from the
directory, is not retried, because waiting changes neither. The Worker reads once as it starts, so a credential a
deployment changed is read at once.

### Membership is asked again at every sign-in through it

The snapshot is an interval old and the read may be failing, so a sign-in through the directory's provider is asked
too, from what the person's own sign-in carries: GitHub's membership endpoint with their token, which is why that
sign-in asks for `read:org`; the `groups` claim of Entra, Okta and GitLab. Identity asks it where the provider's answer
and the person's token are, and carries a verdict on to the sign-in page, not the groups behind it.

- **A member with no account is provisioned at that sign-in**, with the account the read would make, and a trigger in
  the same commit (ADR007) has the Worker record them in the Orchestrator and read the directory at once for their
  roles. The read is buffered behind one already running, which may have listed the group before they joined it.
- **Somebody who is not a member is refused**, account or not, even while the read is failing. The account stays for
  the read to archive: refusing is the sign-in's, departing is the snapshot's.
- **A sign-in that cannot answer says nothing**: no claim, more groups than Entra puts in a token, a GitHub token not
  granted `read:org`, the check failing. An account is let in, and an arrival waits for the next read. GitLab never
  refuses: the read counts members of groups shared with the group, which neither of its claims lists, so its silence
  is no answer.

A refusal is only ever the provider's own answer, because it holds when nothing else is working.

Each directory says in its own terms that someone has left, and each is read that way: a blocked GitLab user,
a disabled Entra account, a suspended or deprovisioned Okta user is absent from the snapshot. GitLab's token
bots are left out, since it lists them as members. Any page refused, missing or not the list it should be
fails the run rather than being read as empty, and a rate limit — GitHub's, Graph's `Retry-After`, Okta's and
GitLab's reset headers — is the one failure the run waits out.

### What a person is called is chosen, as Dex maps claims

A person's address and name are read through selectors: per field, an ordered list of claim names for a
sign-in entry (`claims`) and of dotted field paths for the directory (`platform:directory:attributes`), the
first holding text winning. Every type comes with its own list, and a list an installation gives replaces the type's
for that field. Behind either stands the type's last resort, a no-reply address or a login, so nobody is provisioned
blank. Paths rather than a template, because choosing a field is what an installation needs, and a template language is
something more to learn and keep safe. The id has no selector: it is the link the two halves share.

Identity is provisioned first and mints the identifier; the Orchestrator adopts it, per the
identifier-authority rule in [ADR007](./adr007-execution-and-synchronization.md).

### Everybody starts with a role

A person invited, provisioned by a read or arriving at sign-in starts with `platform:userManagement:defaultRole` —
Viewer unless the installation names Contributor, Maintainer or none — so a first sign-in does not land on a Portal
with nothing in it. Without role bindings it is a starting point an administrator changes; with them, membership
itself confers it beside what the bindings do, so the directory's answer is exact even for somebody it binds to
nothing. Administrator is never a default. A registration that does not speak for roles — an arrival at sign-in —
changes none somebody already holds.

**The account records which directory provisioned it**, rather than inferring it from the presence of
an external login. That inference fails in exactly the case the rules below exist for: unlinking the
login is the thing being refused, so an account would stop being directory-sourced the moment
somebody tried to detach it.

### A directory-sourced account cannot be severed from its directory

Two operations are refused, both at the point every caller passes through rather than hidden in the
UI. A page that omits a button protects only the callers who go through that page.

**Unlinking the directory's own login.** It is the only thing tying the member to the account.
Removing it does three things at once: the next sync stops matching them and provisions a duplicate;
the orphaned original is absent from the roster and is archived as a leaver; and until that happens
they may retain access through whatever credential is left.

**Holding a local password.** If a directory-sourced account can hold one, removing someone from the
organisation stops removing their access, which is the whole reason the directory is authoritative.
This is an explicit refusal rather than an accident of the address format: GitHub currently supplies a
`users.noreply.github.com` address that accepts no mail, so a reset link goes nowhere — and that stops
protecting anything the moment a directory supplies real addresses.

### The bootstrap administrator is never the directory's

The bootstrap administrator is the way in when a directory or its sign-in is broken, so no directory may reach it.
It cannot link an external login, neither from its account page nor by a provider proving its address. Identity's
list of a directory's accounts leaves out every seeded principal, so a sync never counts one as a leaver, and the
archive and provision endpoints refuse one. Without these, an administrator linked to a directory identity outside
the roster was archived by the first read, and nothing could restore it: no sync carries a seeded principal
between the services.

### Deprovisioning refuses an implausible snapshot

A run that would archive more than a configured share of the accounts it knows about archives nobody,
logs loudly, counts itself among the Worker's failed syncs (`lembos.directory_sync.failures`, outcome
`refused`) so an alert can say so, and **still provisions joiners**.

A truncated page, an expired installation token, and a revoked application all look identical from
inside the process — like the whole organisation leaving at once — and archiving is undone by hand,
one principal at a time. The two halves fail independently on purpose: distrusting a set of departures
is not a reason to leave a new member unable to sign in.

Departure archives rather than deletes, on both sides. The audit trail a person authored has to
outlive their access, which the restricted actor foreign key enforces. The Orchestrator archives first and
Identity second, at the version the departure left, so a sync for the leaver started before they left —
which read them still here — cannot reopen their account by writing after the archive (ADR007).

## Consequences

### Positive

- **Deprovisioning exists.** Reconciling a full snapshot detects leavers, which a self-service path
  structurally cannot — and a leaver's next sign-in is refused before the read has noticed, even while it is failing.
- **Onboarding is instant where the sign-in can answer.** A member signs in the moment they are added, and holds
  their roles a read later.
- **No dual write on this path, and so no trigger row.** One Workflow owns both writes, so no local
  commit precedes it. That is a property of onboarding the platform *discovers*; a decision the
  platform *makes* — an invitation, an archival, a role change — commits first and is handed off
  through the durable trigger in [ADR007](./adr007-execution-and-synchronization.md).
- **The directory is pluggable.** GitHub, GitLab, Entra and Okta are adapters behind one interface, and a
  fifth is another adapter rather than a change to the sync.
- **Small organisations are still served**, which is why this is a configuration decision.
- **A broken read cannot empty the platform**: the guard archives nobody on an implausible snapshot, and joiners are
  still provisioned.

### Negative

- **The sign-in check is only as good as the provider's setup.** A groups claim filtered to leave out the group
  refuses everybody who signs in through that provider until it is fixed; the bootstrap administrator signs in with a
  password and is unaffected. A claim left unset only costs speed: arrivals wait up to one sync interval.
- **GitHub asks everybody for `read:org`**, and its consent screen says so: the price of an answer from GitHub itself
  rather than from the read.
- **The mode is deployment-wide, not per-user.** With `DirectorySourced`, contractors outside the directory cannot be
  invited. A per-principal origin is deferred
  ([LEP 0001](../../leps/0001-deferred-capability-register/README.md)).
- **Switching modes is not symmetric.** Accounts provisioned from a directory keep their guards after
  a switch to `SelfManaged` — they are still directory-sourced and still cannot hold a password.
  Converting one would hand a departing person a credential on the way out.
- **An account-creation surface over HTTP.** Provisioning needs an API on Identity, the one place this
  design adds privilege. It is gated on a permission no person holds, checked on the token validation
  scheme, and bound to an unpublished listener, with the refusals tested as first-class cases.
- **The guard has a blind spot.** A directory that reports a plausible-looking subset — a few people
  short, repeatedly — is believed, because the guard reasons about the size of a change rather than
  its truth. It converts a catastrophic failure into a slow one.

---

← [ADR009: API Surface and Service Defaults](./adr009-api-surface-and-service-defaults.md) · [Index](./README.md) · [ADR011: Execution Targets](./adr011-execution-targets.md) →
