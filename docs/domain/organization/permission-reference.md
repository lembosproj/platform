# Organization — Permission Reference

Permissions live in `Lembos.Core`, not in the Orchestrator's Domain project, because Identity and the Portal need the
same closed set without depending on the Orchestrator's domain model. `Permission` has a private constructor, so only
its declared instances exist: `GetPublic()` is the catalog a role may grant, and `GetInternal()` the platform's own
(below). `Parse` checks the shape of a claim string first and then that the value is registered, since a well-formed
string can still name nothing.

| Scope                                                  | Read                                 | Other actions                                             |
|--------------------------------------------------------|--------------------------------------|-----------------------------------------------------------|
| Catalog: components, systems, domains, resources, apis | `catalog:{resource}:read`            | `write`, `archive`                                        |
| Catalog: documentation                                 | The entity's own `read`              | `refresh`                                                 |
| Delivery: environments, placement-rules                | `delivery:{resource}:read`           | `write`, `archive`                                        |
| Delivery: environment-instances, workload-instances    | `delivery:{resource}:read`           | `write`                                                   |
| Delivery: releases                                     | `delivery:releases:read`             | `write`, `promote`                                        |
| Delivery: states                                       | `automation:workflows:read`          | `unlock`                                                  |
| Automation: workflows                                  | `automation:workflows:read`          | `write`, `cancel`, `approve`                              |
| Infrastructure: blueprints, execution-targets          | `infrastructure:{resource}:read`     | `write`, `archive`                                        |
| Infrastructure: credentials                            | `infrastructure:credentials:read`    | `write`                                                   |
| Infrastructure: artifacts                              | `infrastructure:artifacts:read`      | `write`, `quarantine`                                     |
| Governance: policies                                   | `governance:policies:read`           | `write`, `archive`                                        |
| Governance: audit log                                  | `governance:audit-log:read`          | —                                                         |
| Users                                                  | `organization:users:read`            | `organization:users:invite`, `organization:users:manage`  |
| Groups                                                 | `organization:groups:read`           | `organization:groups:write`, `organization:groups:manage` |
| Roles                                                  | `organization:roles:read`            | `organization:roles:manage`                               |
| Service accounts                                       | `organization:service-accounts:read` | `organization:service-accounts:manage`                    |
| Notifications                                          | `organization:notifications:read`    | `organization:notifications:deliver`                      |
| The platform's own machines                            | —                                    | `internal:{use}:{act}` (see below)                        |

`organization:notifications:deliver` delivers what an event tells people into their inboxes: the platform holds it to
write inboxes and owe deliveries. No field of the API sends that command, so only the platform's own trigger uses it. Sending a
delivery on — to email, Slack or Teams — is the Notifier's, under an internal permission.

A group's webhooks have no permission of their own: they are among the group's settings, as its notification
destinations are, so `organization:groups:write` with reach over the group adds, changes, pauses, rotates, tests and
removes them and sends a delivery again, and `organization:groups:read` with reach reads them and their delivery logs
([ADR020](../../architecture-decisions/adr020-webhooks-and-the-event-catalog.md)). Those reads take reach, where a
`:read` elsewhere reads every row: a webhook's URL can carry its receiver's token, and its log holds every body sent.
The list an environment's, a component's or a resource's page shows of the webhooks its events reach leaves out those
of groups the reader does not reach, rather than refusing the page.

Inviting a user is its own permission, distinct from general user management, so a team lead can be
granted invite rights without full user-management rights.

Service accounts have their own `read` and `manage`, apart from the user permissions. Which machines exist, what they
reach, and which of them may act for a person is more sensitive than a staff list, and it is the first thing worth
enumerating during an incident. Maintainer holds the read as well as Administrator, because approving someone else's
deployment means seeing what automation can act on it. The list does **not** hide the platform's own account: an
answer to "which machines can act here" that omits the most privileged principal is worse than no answer.

The audit log has a read of its own, apart from `governance:policies:read`. A trail is more sensitive than the
entities it describes — it is the first thing worth enumerating in an incident — and an installation that wants it
withheld from a role must not have to take away the policies that role is governed by. Every default person role
holds it.

A `:read` permission reads every row of its type. Reach — the ownership layer — narrows what a principal may change, not
what they may see; the reasons are in [ADR006](../../architecture-decisions/adr006-three-layer-authorization.md).
Narrowing what somebody sees is done by withholding the permission from their role, and secret material is never
readable whatever the role. One type of read asks for two: a connection check or a reading of a source is work, read under
`automation:workflows:read`, and also under the read permission of what it checked — a target, a credential or a
blueprint — since what it found is that subject's to show ([ADR012](../../architecture-decisions/adr012-workflows.md)).

Three aggregates carry an extra action beyond read/write/archive, and in each case the reason is the same:
**the action would be worthless if everyone who could do the ordinary thing could also do it.**

| Aggregate | Read                            | Write                            | Extra action                          |
|-----------|---------------------------------|----------------------------------|---------------------------------------|
| Artifacts | `infrastructure:artifacts:read` | `infrastructure:artifacts:write` | `infrastructure:artifacts:quarantine` |
| Workflows | `automation:workflows:read`     | `automation:workflows:write`     | `automation:workflows:approve`        |
| Releases  | `delivery:releases:read`        | `delivery:releases:write`        | `delivery:releases:promote`           |

Quarantine is separate from write because it is a supply-chain decision, not a publish. Whoever responds to
a disclosed CVE needs to stop a build shipping without also gaining the ability to register new ones — and
that response cannot wait for someone with reach over the owning group, which is why quarantine skips the ownership
layer. One other command does: saying that a repository was pushed to.

That one is `catalog:documentation:refresh`. A CI system's service account holds it, to have the documentation a push
touched read again ([ADR021](../../architecture-decisions/adr021-documentation-from-team-repositories.md)). One
repository serves several teams, so the account reaches documentation whoever owns the entity, and holding each entity's
write permission for that would let a pipeline edit the catalog. Setting a source, or asking for a read from the Docs
tab, stays under the entity's write permission and reach. The built-in Maintainer holds it, the role a CI system's
account is given; so does the Administrator.

Approval is separate from write because the domain refuses self-approval. A policy asking for an approver is asking for
a *second person* to have looked, so if requesting and approving were one permission every requester would already hold
the authority the gate exists to require. The built-in roles are split accordingly: Contributor may request and not
approve, Maintainer may approve and not request. `automation:workflows:approve` is the permission for agreeing to plans
and releases alike. Holding it is not enough on its own: a person agrees to work only where a policy asks for people and
its scope admits them — members of the group that owns the work, or of it and the groups above it
([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)). A role is held across the platform, so the
scope, not the permission, says whose work a person may agree to.

Releasing a lock on state Lembos keeps (`delivery:states:unlock`) is a permission of its own, held by the Administrator
alone. A lock is what stops two groups writing one record of what stands: released under a group still going, the next
group writes beside it, so it is for a lock a group left behind and is audited. What Lembos keeps of a state — its
versions and who holds it, never its content — is read under `automation:workflows:read`, with the group executions that
wrote it.

`delivery:releases:promote` holds a subject's releases and lets them go on again: suspending them, everywhere or into
the environments and stages named, and resuming them. It is separate from write because making a release and deciding
when releases may move are different acts. The built-in Contributor and Maintainer both hold it. It never agrees to a
release going into an environment: that is `automation:workflows:approve`, as for a plan, and never the person who made
the release.

## Internal permissions

What the platform's own machines do — drive a workflow's steps, obtain a secret for one purpose, record what a check or
an endpoint answered, sweep what retention has made due — is under permissions of its own, in the `internal` scope:
`InternalPermissionNames` as constants, one nested class per use, and `Permission.Internal` as instances. A person doing
any of it would be a defect rather than a decision. `IsInternal` answers for an instance, and `IsInternalValue` for a
claim string, by its scope rather than by a list.

| Use            | Permission                               | What it allows                                                                           | Held by                  |
|----------------|------------------------------------------|------------------------------------------------------------------------------------------|--------------------------|
| Execution      | `internal:execution:logs`                | A step's live log, as its tool prints it                                                 | Executor                 |
|                | `internal:execution:target-sessions`     | A session in a target's account — a usable secret                                        | Executor                 |
|                | `internal:execution:source-credentials`  | The credential a module or chart is fetched with — a usable secret                       | Executor                 |
|                | `internal:execution:state`               | Access to the state Lembos keeps for a group — a usable secret — and reads and writes    | Executor, the platform   |
|                | `internal:execution:workflows`           | A workflow's steps as they move and what they built; making a check, ending an attempt   | Executor, the platform   |
| Checks         | `internal:checks:material`               | What a credential presents, for the check that tries it — a usable secret                | Executor                 |
|                | `internal:checks:record`                 | What a check of a credential, target or version found; a source's interface              | Executor                 |
| Directory      | `internal:directory:credential`          | The directory's credential, narrowed to reading it — a usable secret                     | Provisioner              |
|                | `internal:directory:people`              | Registering who the directory names; a first sign-in; a departure                        | Provisioner              |
|                | `internal:directory:reads`               | How a read of the directory went                                                         | Provisioner, Executor    |
|                | `internal:directory:accounts`            | Identity's accounts, on its internal listener; a machine's sign-in client; what it took  | Provisioner              |
| Notifications  | `internal:notifications:send`            | What a destination is owed and how sending went; a destination's code                    | Notifier                 |
|                | `internal:notifications:chat-credential` | The Slack app's token or the Teams bot's — a usable secret                               | Notifier                 |
|                | `internal:notifications:mail-relay`      | The mail relay's login — a usable secret                                                 | Notifier                 |
|                | `internal:notifications:account-mail`    | Identity's account mail, whose links open the account they name                          | Notifier                 |
| Webhooks       | `internal:webhooks:publish`              | Owing each webhook the events about what its group owns                                  | the platform, in-process |
|                | `internal:webhooks:send`                 | What a webhook is owed, its test event, what its endpoint answered                       | Notifier                 |
|                | `internal:webhooks:signing-key`          | A webhook's signing key — a usable secret                                                | Notifier                 |
| Reconciliation | `internal:reconciliation:observe`        | What an environment or workload instance is doing, and the drift checks the sweep starts | Reconciler               |
| Retention      | `internal:retention:audit-log`           | Removing audit entries past retention, each batch leaving an entry                       | Executor                 |
|                | `internal:retention:transcripts`         | Removing step transcripts past retention                                                 | Executor                 |
|                | `internal:retention:drift-checks`        | Removing drift checks an instance no longer keeps: past its latest three, told nobody    | Executor                 |
|                | `internal:retention:webhook-deliveries`  | Removing webhook deliveries past thirty days                                             | Notifier                 |
| Watching       | `internal:watching:inboxes`              | Hearing when anybody's inbox changes, so one stream per Portal pod carries every bell    | Watcher                  |

Each use that yields a secret has a permission of its own, so which secrets a machine can obtain is which of these its
role holds: the Notifier can be issued the Slack app's token and never a source credential, the Directory Synchronizer
the directory's credential and never the mail relay
([ADR018](../../architecture-decisions/adr018-connection-checks-and-source-access.md)). Every issue is audited on the
credential.

A machine role holds the internal permissions of its uses and public reads, and never a public write. Where a person
does the same act through a public operation, the machine has an internal twin of it, named for its fact and sharing the
routine: the Directory Synchronizer records a first sign-in and a departure where an administrator activates and
archives. The Agent Runner is the exception: it acts as a person, by delegation, and holds
Viewer, so an agent can read and cannot change anything. Commands under a `read` permission, which change a person's own
notification settings, are refused to an account acting for that person.

A person who needs what a credential reaches asks for work at an instance, and the Execution Agent performs it. A
person who wants a fresh answer about a target, version or credential asks for a check (`request…Check`), which stays
open to them.

A role that grants an internal permission is machine-only (`Role.IsMachineOnly`, `BuiltInRole.IsMachineOnly`). It is
derived from what the role grants, never stored, so there is no second fact to disagree with. Executor, Provisioner,
Reconciler, Notifier and Watcher are machine-only for that reason; Administrator is `Permission.GetPublic()` —
everything a person may hold. The rule is enforced at every point a person could come to hold one; the decision is in
[ADR006](../../architecture-decisions/adr006-three-layer-authorization.md):

- **Orchestrator.** A role somebody builds draws on the public catalog alone: creating or changing one to grant an
  internal permission is refused, and `permissions` lists only the public ones. A person cannot be assigned a
  machine-only role, and neither can a service account other than the platform's own.
- **Directory.** The worker refuses to start with a role binding that names a machine-only role. The
  sync skips one that has become machine-only since.
- **Identity.** `ReplaceRoles` refuses a machine-only role for a person's account. Token issuance and
  introspection withhold every value in the internal scope from a person whatever roles they hold, so an
  assignment that predates the rule still confers nothing.

Every command and query declares the permission it requires as a `PermissionNames` or `InternalPermissionNames`
constant, and a startup check refuses to boot if one declares none or names a value outside the set
([ADR008](../../architecture-decisions/adr008-orchestrator-application-layer.md)). Both failures are invisible at
runtime: an ungated request is reachable by any authenticated caller, and a misspelled permission gates nothing while
looking configured.

A workflow and its group executions use `automation:workflows:*` whatever their subject, because building a resource or
an environment's foundation is the same act as deploying a component. `cancel` asks a group to stop, which takes
a permission apart from `write` so a role may start work without stopping other people's. One type of aggregate shares
permissions rather than declaring its own: `InstanceSpec` uses `catalog:components:*`, whatever its
subject, because a spec is the developer's declaration about a catalog entry they already hold write on.

---

← [Organization — Behaviors](./behaviors.md) · [Domain index](../README.md) · [Automation — Domain Model](../automation/README.md) →
