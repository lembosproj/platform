# Organization — Behaviors

## Invite a user

```mermaid
sequenceDiagram
    actor Admin
    participant User

    Admin->>User: new User(name, email)
    User-->>User: Status = Invited
    User-->>User: raise UserCreatedDomainEvent(email)
    Admin->>User: AssignRole(default role)
```

The invited person starts with the installation's default role — Viewer unless it names Contributor, Maintainer or
none — which an administrator changes as any other (ADR010).

`ResendInvitation` asks for the invitation again, for a link that was lost or has passed its day. A change to the
person's roles before they accept leaves the link they have good: Identity restamps an account whose roles change only
once it is in use, since an invited one has signed in nowhere. It raises `UserInvitationResentDomainEvent`, which starts
provisioning again — the account is found already there, the person is
re-read, and a link minted then is sent only if they are still invited. Refused once they have accepted or been
archived, and where a directory owns membership, as inviting is.

## Register a user from the directory

Nobody creates themselves an account. A user enters the platform one of two ways — an
administrator's invitation, or an external directory that lists them as a member — and membership
is never decided by a rule matched against what a sign-in claims. The directory answers it either
in the Worker's read, or at a sign-in through its own provider, which then makes the account and
has the Worker register it. See
[ADR010](../../architecture-decisions/adr010-directory-sourced-onboarding.md).

```mermaid
sequenceDiagram
    participant Sync as Platform Worker
    participant Identity as Identity Server
    participant App as Application layer
    participant Entity as User

    Sync->>Identity: Provision account for directory member
    Identity-->>Sync: Account id (minted here, or matched by external login)
    Sync->>App: RegisterUserCommand(id, name, email)
    App->>Entity: CreateSelfRegistered(id, name, email)
    Entity-->>Entity: raise UserCreatedDomainEvent(email)
    Entity-->>Entity: Status forced to Active
```

The id comes from Identity and is adopted here rather than minted — the identifier-authority rule
in [ADR007](../../architecture-decisions/adr007-execution-and-synchronization.md), and what makes a
token's `sub` resolve to a row on both sides. It is also what makes the write idempotent: the
directory sync's activity is delivered at least once, and a redelivery finds the user it created.

`CreateSelfRegistered` keeps its name because the state it produces is unchanged — Active on
arrival rather than Invited, because membership was proved elsewhere rather than pending
acceptance. It does not assign a role: the entity has no way to resolve a seeded role's id, so the
Application layer assigns what the directory confers and the default role beside it.

Roles are reconciled only when the command speaks for them. One with none — a member's arrival at
sign-in, recorded before the directory is read — leaves somebody already registered as they are.
Where role bindings hand roles to the directory, the set it sends is exact, the default role
included: an empty one takes everything else away.

## Deprovision a user from the directory

The half self-registration never had. Reconciling against a **full snapshot** — never a delta —
is what makes a leaver detectable at all: a delta reports only the people it remembered to
mention, and the one it forgets is exactly the one whose access should have been removed.

Archived, never deleted. The audit trail a person authored has to outlive their access, which is
why the actor foreign key is `Restrict`.

A run that would archive an implausible share of known accounts archives nobody and says so. A
truncated page, an expired token and a revoked App all look identical from here — like the whole
organisation leaving at once — and archiving is undone by hand, one principal at a time. Joiners
are still provisioned in that run: distrusting departures is not a reason to leave a new member
unable to sign in.

What the sync does to a person is the Directory Synchronizer's own, under `internal:directory:people`: it registers
who the directory names (`RegisterUserCommand`), records a departure (`RecordDirectoryDepartureCommand`, which
archives) and, told by Identity, an invited person's first sign-in (`RecordFirstSignInCommand`, which activates). The
last two do what an administrator's `ArchiveUserCommand` and `ActivateUserCommand` do, under the synchronizer's
permission rather than theirs, so its role holds no person's authority over people
([ADR006](../../architecture-decisions/adr006-three-layer-authorization.md)). Each answers a redelivery that finds the
person already so.

## Status transitions

All three of User's transitions, and Group's and Role's, raise audit events. The audit trail is built
entirely from domain events, and "who de-provisioned this account, and when" has to be answerable from
it — under GDPR-scope auditing that is a requirement rather than a nicety.

A User's and a Role's transitions also start the Identity-side work. Locking the account, revoking tokens and
updating the security stamp are a cross-service effect, so the event maps to a durable Workflow trigger
written in the same transaction as the transition, per
[ADR007](../../architecture-decisions/adr007-execution-and-synchronization.md). The mapping is a pure
function and not a handler — see
[ADR008](../../architecture-decisions/adr008-orchestrator-application-layer.md) — so an event has
exactly one consequence beyond its audit entry, and there is no second, competing trigger.

## Assign or remove a Role

```mermaid
sequenceDiagram
    actor Caller
    participant User
    participant Trigger as Workflow trigger
    participant WF as UserIdentitySyncWorkflow
    participant Identity as Identity Server

    Caller->>User: AssignRole(role, assignedById)
    User-->>Trigger: raise UserRoleAssignedDomainEvent
    Note over Trigger: row written in the same transaction
    Trigger->>WF: start (dispatched after commit)
    WF->>Identity: push the user's current roles as claims, at the version it read
    Note over Identity: a push older than the account's version changes nothing
    WF->>User: ConfirmIdentitySynced(version it read)
    Note over User: the wait clears#59; the person's Portal renews their token
```

Runs for one person can overlap, so each push says which version of the user it read, and Identity refuses one older
than the account has taken: the newer read wins whichever push lands last (ADR007).

A role assigned or removed, an archive and a restore each record the concurrency token they were made at
(`PendingAccessConcurrencyToken`), and the person awaits Identity until the sync confirms a read of that token or later —
`ConfirmUserAccessSynced`, after the roles push was accepted. Until then the person's page says the change is not
yet in effect, since the tokens Identity issues still carry the old access. The confirmation touches the person and is
announced, which is what tells their open Portal to renew its token (ADR006); an older read leaves the wait in place,
and a confirmation with nothing awaited is a no-op. A rename, a new address and the first sign-in await nothing: none
changes what a token carries, and the first sign-in is Identity's own report. Seeded principals never await, since no
sync runs for them.

`AssignRole` and `RemoveRole` take the role's name from the role found, never from the caller, and both are no-ops
when the assignment already does or does not exist.

`User.AssignRole` refuses a role whose `IsMachineOnly` is true — one that grants an
[internal permission](./permission-reference.md#internal-permissions) — naming the permissions that made it so. The
refusal comes before the no-op check, so re-asserting such a role is refused rather than accepted as already done.
`ServiceAccount.AssignRole` refuses one too, on an account the platform does not declare. A directory sync skips a
machine-only role instead of refusing the registration, so one bad binding cannot stop a group being
onboarded; the worker refuses to start with such a binding in the first place.

## Reparent a Group

```mermaid
sequenceDiagram
    actor Caller
    participant App as Application layer
    participant Group

    App->>App: walk ancestor chain of the intended parent
    App->>Group: ChangeParent(parentGroupId, ancestorIds, modifiedBy)
    alt this Group's own Id is in ancestorIds
        Group-->>App: throw (would create a cycle)
    else
        Group-->>Group: raise GroupParentChangedDomainEvent(old, new)
    end
```

The cycle check is a single containment check, but it works only because the Application layer walked
the chain and passed it in — a single `Group` cannot see the rest of the hierarchy.

Reparenting moves authority, since reach inherits downward. The event carries both the old and the new
parent, because "which subtree did this group leave" is what an auditor asks.

## Add or remove a Group member

`AddMember` and `RemoveMember` raise `GroupMemberAddedDomainEvent` and `GroupMemberRemovedDomainEvent`. Membership
decides which claims a person carries, so each starts that member's `UserIdentitySyncWorkflow`, as a role change does.

## Change a Role's permissions

```mermaid
sequenceDiagram
    actor Admin
    participant Role
    participant WF as RolePermissionsSyncWorkflow
    participant Identity as Identity Server

    Admin->>Role: ReplacePermissions(permissions, modifiedBy)
    Role-->>WF: RolePermissionsChangedDomainEvent, through a trigger
    WF->>Identity: push the role's permissions
    WF->>Role: ConfirmIdentitySynced(version it read)
    Note over Role: the wait clears#59; every holder's Portal renews their token
```

A permission change, an archive and a restore await Identity as a person's access change does, and the role sync
confirms once the role's definition was accepted (`ConfirmRoleAccessSynced`). Every holder's Portal follows the
roles its person holds, so the confirmation is what renews their tokens. Built-in roles never await: both services
seed them, and startup's reconciling of a drifted set is not a change either has to carry to the other.

Every command on a built-in role is refused, so nobody changes one through the API. The aggregate also refuses
`AddPermission` and `RemovePermission` on a built-in role; only `ReplacePermissions` changes its set, which is what
startup uses to reconcile it with `BuiltInRoles`.

`CreateRole`, `AddRolePermission` and `ReplaceRolePermissions` refuse an internal permission: a role somebody builds
draws on the public catalog alone, which is all `permissions` lists. The platform's own machines hold internal
permissions through their built-in roles, which nobody edits; a custom role granting one could be given to nobody, and
re-scoping one people already hold would give every holder an internal permission without assigning anybody anything.

## A machine acts on the platform

A `ServiceAccount` is never a member of a Group. Instead, it holds an explicit grant, over named group
subtrees or over the whole organisation. Its permissions come from roles on `Principal` exactly as a person's do:
there is no separate machine permission model and no bypass.

`GrantScope`, `RevokeScope`, `GrantOrganizationReach`, `RevokeOrganizationReach`, `AssignRole` and `RemoveRole` are
each no-ops when the grant or assignment already does or does not exist, as on `User`.

`ReachesWholeOrganization` reaches every group, including ones created after the grant. It is the starting
state of the platform's own background machines (`BuiltInServiceAccount.ReachesWholeOrganization` — the
Execution Agent, the Drift Reconciler and the AI Agent Runner), applied when the account is first seeded and
never again, so narrowing one survives a restart. Revoking it leaves `ScopeGroupIds` in place: an operator
grants the subtrees a machine should keep, then narrows it, with no interval where it reaches nothing. All
three reach operations refuse the platform principal, whose reach is the bypass rather than a grant.

The reach commands are gated on `organization:service-accounts:manage` and not on the caller's own reach, as group
membership is: whoever
may manage service accounts already decides which machine serves which part of the estate. Granting a
subtree checks that the group exists; revoking one does not, so a grant over a deleted group stays
removable.

A declared account's roles are declared in `BuiltInServiceAccounts` and reconciled on every start, after
the built-in roles, the same way a built-in role's permissions are; `AssignServiceAccountRole` and
`RemoveServiceAccountRole` refuse one, because a role given here would be taken back by the next restart
after Identity had issued tokens carrying it. An owned account's roles are assigned by those commands, and
`AssignRole` refuses a machine-only role on one: the permissions in such a role mark acts a person doing
would be a defect, and a team's machine is operated by whoever holds its key — so an owned account holds
what a person could, and the roles that yield secrets stay with the accounts the platform runs itself.

### A team's machine

`CreateServiceAccount` — gated on `organization:service-accounts:manage`, like the rest — creates an
account owned by a group, for a CI system or an integration. The handler mints a client id unique to the account, so
two teams' "github-actions" stay apart and no owned account can collide with a declared one. It mints a key pair,
keeps the public half, and returns the private half once, to be downloaded; a request that carries a `PublicKey`
instead keeps the team's own pair out of the platform entirely. `ServiceAccount.CreateOwned` grants the owner's
subtree as the account's reach; the account acts on its own, never by delegation.

```mermaid
sequenceDiagram
    actor Admin
    participant O as Orchestrator
    participant W as Worker (Directory Synchronizer)
    participant I as Identity

    Admin->>O: createServiceAccount(name, ownerGroupId, roleIds)
    O-->>O: mint client id and key pair, keep the public half, raise ServiceAccountCreatedDomainEvent
    O-->>Admin: ServiceAccountCredential(id, clientId, privateKey) — downloaded once
    O-->>W: trigger ServiceAccountIdentitySyncWorkflow (ADR007)
    W->>O: serviceAccountForSync(id) — account, roles and public keys, under internal:directory:accounts
    W->>I: PUT /admin/accounts/service/{id} — account, roles, status, client and key set
    I-->>I: create or update the account and the confidential client#59; register the keys
    W->>O: confirmServiceAccountProvisioned(id, credentialIssuedAt)
    O-->>O: raise ServiceAccountProvisionedDomainEvent
```

Every event about an owned account — created, key added or removed, role assigned or removed, archived,
restored — is mapped in `WorkflowTriggerMap` to the same workflow on the same partition, and the workflow
is a reconciliation: it reads what is true at dispatch and writes that. The sync is one Temporal activity
rather than a read and a write, so that nothing it carries lands in workflow history by default. Declared
accounts are skipped, as the platform's other seeded principals are; Identity reconciles those from its own
configuration and refuses them on this route.

A key is rotated by `GenerateServiceAccountKey` (or `AddServiceAccountKey`, for a team-made key) and
`RemoveServiceAccountKey`: the next key is minted and downloaded, the signer switches, the old key is
removed. Each change stamps `CredentialIssuedAt` and triggers the sync, which carries the whole set; Identity
replaces the client's key set with it, so a removed key stops verifying on the next sync. A token request carries a
`client_assertion` signed with one key's private half (`private_key_jwt`), which Identity verifies against that set.
`ArchiveServiceAccount` and `RestoreServiceAccount` close and reopen an owned account; Identity disables the
account and revokes its tokens on the sync.

A service account's effective permissions use the same rule as a user's — `Principal.EffectivePermissions`, the union
across active roles — so the two cannot disagree about what "effective" means.

`RequiresDelegation` marks an account that may only act on behalf of a user, never alone — enforced at
the token endpoint, which refuses a `client_credentials` request from one, so every action it takes
stays attributable to the person who asked for it.

`HasUnboundedReach` is set only by `CreatePlatform`, never on an account created at runtime: the
platform's own bypass authority belongs to a named, seeded row an operator can look up and audit, and
`Archive` refuses to touch it.

## Resolve ownership reach

```mermaid
sequenceDiagram
    actor Caller
    participant Handler as Command handler
    participant Groups as IGroupRepository
    participant Authority as OwnershipAuthority

    Caller->>Handler: mutate entity X
    Handler->>Handler: check permission claim
    Handler->>Groups: GetAncestorIdsAsync(X.OwnerId)
    Groups-->>Handler: [owner, parent, grandparent, …]
    Handler->>Authority: Reaches(actor.Groups, X.OwnerId, ancestorIds)
    alt no intersection
        Authority-->>Handler: false → refuse
    else
        Authority-->>Handler: true → evaluate policy, then proceed
    end
```

`OwnershipAuthority` asserts that the supplied chain includes the owning group itself. A caller who
built a chain of *strict* ancestors would otherwise lock the owner's own members out of their own
entity, and that mistake would present as a mysterious denial rather than an error.

## Tell people what waits on them

What an event tells people is decided by `NotificationMap.For` — raise a topic on a scope, or settle a scope it
answers — and delivered by `DeliverNotificationsCommand`, which the `NotifyWorkflow` trigger sends in the
Orchestrator after each commit, per subject and in order (ADR019).

Raising addresses the nearest people who can act: the owning group's active members, else its parent's, and so on up,
stopping at the first level with anybody eligible.

| Topic                                 | Eligible                                                                                                                                                                                                                                                                            |
|---------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `PlanApprovalNeeded`                  | `GroupExecution.CanBeApprovedBy` at an instance step group — holders of `automation:workflows:approve` a waiting policy's scope admits, not the requester, not yet agreed for it; nobody: whoever asked, plus holders of `automation:workflows:write`, told nobody else can approve |
| `ReleaseApprovalNeeded`               | `GroupExecution.CanBeApprovedBy` at a release's destination — the same, never whoever made the release; nobody: whoever asked, plus holders of `automation:workflows:write`, told nobody else can approve                                                                           |
| `InstanceWorkFailed`, `ReleaseFailed` | whoever started it, when a person, plus holders of `automation:workflows:approve`                                                                                                                                                                                                   |
| `CheckFailed`                         | holders of the subject's `write`                                                                                                                                                                                                                                                    |
| `DrainOverdue`                        | holders of `automation:workflows:write` over the placement's owner, once its slot's drain deadline has passed                                                                                                                                                                       |
| `InstanceDrifted`                     | holders of `automation:workflows:write` over the placement's owner, once a drift check finds it changed outside Lembos, or changed differently than before; settled when the drift is put right or the placement leaves                                                             |
| `ReleaseAwaitsDependency`             | whoever made the release, when a person, plus holders of `automation:workflows:approve`, once its destination waits for something it reads that nothing builds; settled when the destination ends                                                                                   |

Each recipient's entry for the scope is raised, or raised again when it exists; settling updates every recipient's
entry for the scope, or one person's when an approval recorded settles only its giver's. Each step is a no-op for an
entry that already reflects the audit entry, so a trigger delivered twice changes nothing.

## Send beyond the inbox

Once the inbox entries are written, the same delivery owes a `NotificationDelivery` to every connected, unpaused
destination that wants the topic and whose channel the installation offers (`INotificationChannelResolver`): each recipient's
own, and the owning group's and each ancestor's that `IncludeSubgroups`, once each. A recipient who never chose gets
their own email made with `DefaultPersonalTopics` when one of those is owed. The Worker reads a delivery
(`GetNotificationDeliveryQuery`) and records its outcome (`RecordNotificationDeliveryCommand`) — for Slack and Teams,
with where it posted it; a delivery whose person is no longer active is read with a reason to skip it and recorded `Skipped`.

A delivery says what its inbox entry says, cut to the same lengths: a title to 256 characters and a summary to 512,
ending in `…` where cut. A failure's summary is often the tool's own errors, which can run to pages; kept longer than
its column, the delivery would fail the commit owing it, and the trigger would retry that commit without end. The
whole error stays with the step, on the page the notification opens.

A delivery keeps its `Scope`. When an answer settles the scope's inbox entries it settles the deliveries too
(`NotificationDelivery.Settle`), unless the answer is meant for one person; one already posted in Slack or Teams raises
`NotificationDeliverySettledDomainEvent`, and the Worker edits the post to say how it ended.

A Slack or Teams destination is checked with the service before it is added, and refused when the platform cannot
reach it there:

- **Slack** (`ISlackWorkspaceReader`): the app must see the member or channel. What Slack calls it is kept as the
  address's `Name`.
- **Teams** (`ITeamsDirectoryReader`): a person gives an email, which Microsoft Graph resolves to their Entra object
  id. A group gives a channel's "Get link to channel" link (`TeamsChannelLink.Parse`). The link must name the bot's
  tenant, and the channel must be one the bot can read in its team, and not private.

Each command takes the address as one member named for its type (`@oneOf`, ADR009): a group's `email`, `slackChannel`
or `teamsChannel`, and the caller's own `slackMember` or `teamsUser`. A person's own channel is changed under
`organization:notifications:read`, a group's under `organization:groups:write` with reach over the group, and the
Worker issues each code under `internal:notifications:send`.

## Read one's own inbox

Listing, counting and marking the inbox act on the caller's entries alone, under `organization:notifications:read`;
another person's id is not found. Every change raises `InboxChangedDomainEvent`,
which is published to the recipient's own topic after the commit.

## Domain event catalog

`WorkflowTriggerMap.For` decides which events start work (see ADR007). Here that is every change Identity has to
hear of — a person's account, roles and memberships, a team's machine and its keys, and a role — and the Worker's
sends: a code, a delivery, and the edit of a posted code or delivery. An event marked "progress" writes no audit entry.

| Event                                                | Raised by      | Trigger                                                                           |
|------------------------------------------------------|----------------|-----------------------------------------------------------------------------------|
| `UserCreatedDomainEvent`                             | User           | constructor (invite or directory registration)                                    |
| `UserNameChangedDomainEvent`                         | User           | `UpdateName` (via `Principal`)                                                    |
| `UserEmailChangedDomainEvent`                        | User           | `ChangeEmail`                                                                     |
| `UserActivatedDomainEvent`                           | User           | `Activate`                                                                        |
| `UserInvitationResentDomainEvent`                    | User           | `ResendInvitation`                                                                |
| `UserArchivedDomainEvent`                            | User           | `Archive`                                                                         |
| `UserRestoredDomainEvent`                            | User           | `Restore`                                                                         |
| `UserRoleAssignedDomainEvent`                        | User           | `AssignRole`                                                                      |
| `UserRoleRemovedDomainEvent`                         | User           | `RemoveRole`                                                                      |
| `UserAccessSyncedDomainEvent`                        | User           | `ConfirmIdentitySynced`, when it clears the wait                                  |
| `ServiceAccountCreatedDomainEvent`                   | ServiceAccount | constructor, `CreateOwned`                                                        |
| `ServiceAccountKeyAddedDomainEvent`                  | ServiceAccount | `AddKey`                                                                          |
| `ServiceAccountKeyRemovedDomainEvent`                | ServiceAccount | `RemoveKey`                                                                       |
| `ServiceAccountProvisionedDomainEvent`               | ServiceAccount | `ConfirmProvisioned`                                                              |
| `ServiceAccountScopeGrantedDomainEvent`              | ServiceAccount | `GrantScope`                                                                      |
| `ServiceAccountScopeRevokedDomainEvent`              | ServiceAccount | `RevokeScope`                                                                     |
| `ServiceAccountOrganizationReachGrantedDomainEvent`  | ServiceAccount | `GrantOrganizationReach`                                                          |
| `ServiceAccountOrganizationReachRevokedDomainEvent`  | ServiceAccount | `RevokeOrganizationReach`                                                         |
| `ServiceAccountRoleAssignedDomainEvent`              | ServiceAccount | `AssignRole`                                                                      |
| `ServiceAccountRoleRemovedDomainEvent`               | ServiceAccount | `RemoveRole`                                                                      |
| `ServiceAccountArchivedDomainEvent`                  | ServiceAccount | `Archive`                                                                         |
| `ServiceAccountRestoredDomainEvent`                  | ServiceAccount | `Restore`                                                                         |
| `GroupCreatedDomainEvent`                            | Group          | constructor                                                                       |
| `GroupParentChangedDomainEvent`                      | Group          | `ChangeParent`                                                                    |
| `GroupRenamedDomainEvent`                            | Group          | `UpdateName`                                                                      |
| `GroupDetailsChangedDomainEvent`                     | Group          | `UpdateMetadata` / `ReplaceTags` / `ReplaceLinks`                                 |
| `GroupArchivedDomainEvent`                           | Group          | `Archive`                                                                         |
| `GroupRestoredDomainEvent`                           | Group          | `Restore`                                                                         |
| `GroupMemberAddedDomainEvent`                        | Group          | `AddMember`                                                                       |
| `GroupMemberRemovedDomainEvent`                      | Group          | `RemoveMember`                                                                    |
| `RoleCreatedDomainEvent`                             | Role           | constructor                                                                       |
| `RoleRenamedDomainEvent`                             | Role           | `UpdateName`                                                                      |
| `RoleDescriptionChangedDomainEvent`                  | Role           | `UpdateDescription`                                                               |
| `RolePermissionsChangedDomainEvent`                  | Role           | `ReplacePermissions` / `AddPermission` / `RemovePermission`                       |
| `RoleArchivedDomainEvent`                            | Role           | `Archive`                                                                         |
| `RoleRestoredDomainEvent`                            | Role           | `Restore`                                                                         |
| `RoleAccessSyncedDomainEvent`                        | Role           | `ConfirmIdentitySynced`, when it clears the wait                                  |
| `InboxChangedDomainEvent`                            | Notification   | any change — progress                                                             |
| `NotificationDestinationAddedDomainEvent`            | Destination    | `PersonalEmail` / `ForPerson` / `ForGroup`                                        |
| `NotificationDestinationConnectRequestedDomainEvent` | Destination    | `ForPerson` (Slack, Teams) / `ForGroup` / `RequestCode`                           |
| `NotificationDestinationCodeIssuedDomainEvent`       | Destination    | `IssueCode`                                                                       |
| `NotificationDestinationConnectedDomainEvent`        | Destination    | `Connect`                                                                         |
| `NotificationDestinationCodePostSettledDomainEvent`  | Destination    | `Connect` / `RecordCodePost`, once a code was posted in Slack or Teams — progress |
| `NotificationDestinationTopicsChangedDomainEvent`    | Destination    | `ReplaceTopics`                                                                   |
| `NotificationDestinationSubgroupsChangedDomainEvent` | Destination    | `ChangeSubgroups`                                                                 |
| `NotificationDestinationPausedDomainEvent`           | Destination    | `Pause` / `Resume`                                                                |
| `NotificationDestinationRemovedDomainEvent`          | Destination    | `Remove`                                                                          |
| `NotificationDeliveryOwedDomainEvent`                | Delivery       | constructor — progress                                                            |
| `NotificationDeliveryRecordedDomainEvent`            | Delivery       | `Record` — progress                                                               |
| `NotificationDeliverySettledDomainEvent`             | Delivery       | `Settle`, once posted in Slack or Teams — progress                                |

---

← [Organization — Lifecycle](./lifecycle.md) · [Domain index](../README.md) · [Organization — Permission Reference](./permission-reference.md) →
