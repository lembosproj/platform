# Organization — Structural Model

```mermaid
graph TD
    Principal["Principal<br/>(abstract)"]
    User["User"]
    ServiceAccount["ServiceAccount"]
    Group["Group"]
    Role["Role"]
    Permission["Permission<br/>(Lembos.Core)"]
    Owned["every owned entity<br/>(all other Modules)"]

    Principal --> User
    Principal --> ServiceAccount
    User -->|"member of (M2M)"| Group
    ServiceAccount -.->|"scope grant over subtree"| Group
    ServiceAccount -->|"owned by (a team's machine)"| Group
    Group -->|"optional parent of"| Group
    Principal -->|"holds (M2M)"| Role
    Role -->|"grants"| Permission
    Group -.->|"owns"| Owned
    Principal -.->|"authored"| Owned
```

`Principal` is table-per-hierarchy: one `Principals` table with a discriminator. People and machines
differ by a handful of columns and are constantly queried together — every audit join reaches a principal
without caring which type it is — so one table avoids a union on the hottest read in the model. The cost is
that subtype-only columns are nullable in the database, which is why rules like "only a User may be
`Invited`" are guards in the domain rather than constraints in the schema.

**Groups are for people.** A ServiceAccount is never a member of one. Membership is how humans are
organised and how reach is inherited downward; a machine instead holds an explicit scope grant over named
subtrees, so reorganising a team cannot silently move an integration's authority. The dotted edge above is a
grant, not membership. A machine may instead reach the whole organisation (`ReachesWholeOrganization`), which
covers groups created later — the platform's own background machines start that way — and keeps its subtree
grants for when it is narrowed.

A machine a team created is additionally **owned** by a Group (`OwnerGroupId`, a restricted foreign key as
every other owned entity's is), which is the team that answers for it and the subtree it reaches from the
start. Ownership is still not membership: the owner is who to ask, not where the machine belongs. The
platform's own machines have no owner; `IsDeclared` tells the two types apart, derived from the reserved
identifiers rather than stored. An owned account carries its client id and its public keys (`ServiceAccountKey`,
one JSON column, read and replaced whole); see [Lifecycle](./lifecycle.md#serviceaccount). Nothing secret is stored
for any machine.

`User` and `Role` each carry `PendingAccessConcurrencyToken`, from which `AwaitsIdentitySync` is derived: a change to
what the person may do, or what the role grants, waits there until Identity confirms it. See
[Behaviors](./behaviors.md#assign-or-remove-a-role).

`User.Groups`, `Group.Members`, and `Principal.Roles` are direct M2M skip navigations. The relationships
carry no data beyond their existence — "since when" and "assigned by" are audit facts already held by
`UserRoleAssignedDomainEvent` and `GroupMemberAddedDomainEvent` — so there is nothing for a join entity
to hold.

`Group.ChildGroups` is read-only. The parent-child edge is written from the child's side via
`ChangeParent`, which is the only place the cycle check can be applied; one writer means one set of
guarantees.

## Notification

A person's inbox entry (ADR019) — an aggregate of its own, unique per recipient (a User's id) and `Scope`, so the same
question asked again is the same entry. `Scope` is what was asked, as a path such as `group-execution/<id>/approval`.
Its `Topic` is one of `NotificationTopic`, and its title and summary — the event's own audit sentence — are cut to 256
and 512 characters, ending in `…`.

It refers to its subject only through `Opens` (a `NotificationPage`: the page its decision or fix is made on, as ids) and
its scope — never a navigation. It keeps the audit entry it last reflects, so delivering one twice changes nothing. It
raises nothing for the audit trail: `InboxChangedDomainEvent` is progress, read after the commit to tell its
recipient's open pages.

## NotificationDestination

Somewhere notifications go besides the inbox (ADR019): a person's own channel, or a group's. Unique per owner and
address. It carries the topics it wants and, for a group's, whether it also carries what subgroups own and whether it
is paused. It is `Pending` until the code sent to the address is entered, then `Connected`. The code is stored hashed,
never in clear, and stops working a day after it is issued. In Slack and Teams the destination also records where the
latest code was posted, so the post can say what became of it.

`DefaultPersonalTopics` — the approvals — is what a person's own email carries until they choose.

A `NotificationAddress` is one record per type, each checking its own value and naming only what its type has:

| Type                  | Whose  | Channel | Holds                                                               |
|-----------------------|--------|---------|---------------------------------------------------------------------|
| `AccountEmailAddress` | Person | Email   | Nothing: the account's address as it is when sent                   |
| `EmailAddress`        | Group  | Email   | `Email`, in lower case                                              |
| `SlackMemberAddress`  | Person | Slack   | `MemberId` (U…, W…), and `Name` as Slack had it                     |
| `SlackChannelAddress` | Group  | Slack   | `ChannelId` (C…, G…), and `Name` — `#platform-alerts`               |
| `TeamsUserAddress`    | Person | Teams   | `ObjectId` in Microsoft Entra, and `Name` as Entra had it           |
| `TeamsChannelAddress` | Group  | Teams   | `ChannelId` (`19:…@thread.tacv2`), and `Name` — `Platform › alerts` |

A name is what the place was called when it was added; `IsSamePlaceAs` compares type and id, so a renamed channel added
again is the same destination.

## NotificationDelivery

One notification owed to one destination, and how sending it went. Unique per audit entry and destination. It says what
the inbox entry says, cut to the same lengths, and links to the inbox entry only for a person's own destination. It
keeps the scope its question was asked under, so the answer can find it, and, for Slack and Teams, where it was posted,
so the post can be edited to say how the question was settled.

## Built-in roles and groups

Seeded on startup with well-known ids shared between the Orchestrator and Identity Server:

| Role          | Id                                     | Grants                                                                                                                                                                                                                                                                                                       |
|---------------|----------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Contributor   | `00000000-0000-0000-0000-000000000100` | Full access to every Catalog entity, instance specs included, and to work at instances and releases, holding and resuming a subject's releases included; never agrees to work. Read-only elsewhere, service accounts excepted                                                                                |
| Maintainer    | `00000000-0000-0000-0000-000000000200` | Full access to Infrastructure, environments and their placement rules, and Governance; agrees to plans and releases where a policy's scope admits them, and holds and lets go a subject's releases; never requests work. Read-only on Catalog, except asking for documentation to be read again after a push |
| Viewer        | `00000000-0000-0000-0000-000000000700` | Every read a person may hold, derived from the closed set, so a new read belongs to it on the day it is added. What everybody holds as they join, unless the installation names another default role                                                                                                         |
| Administrator | `00000000-0000-0000-0000-000000000300` | Every permission a person may hold ([`Permission.GetPublic()`](../../../src/Shared/Lembos.Core/Authorization/Permission.cs)) — none of the [internal](./permission-reference.md#internal-permissions) ones                                                                                                   |
| Provisioner   | `00000000-0000-0000-0000-000000000400` | Held by the Directory Synchronizer: onboards and deprovisions people and reads the directory                                                                                                                                                                                                                 |
| Reconciler    | `00000000-0000-0000-0000-000000000500` | Held by the Drift Reconciler: records what running instances do and asks for the drift checks that are due; no write to desired state                                                                                                                                                                        |
| Executor      | `00000000-0000-0000-0000-000000000600` | Held by the Execution Agent: carries out work against connected accounts, runs checks, and sweeps what retention has made due                                                                                                                                                                                |
| Notifier      | `00000000-0000-0000-0000-000000000800` | Held by the Notifier account: sends notification deliveries and webhook deliveries, and issues the code that connects an address                                                                                                                                                                             |
| Watcher       | `00000000-0000-0000-0000-000000000900` | Held by the Portal Watcher: the Viewer's reads and every inbox's changes, so one stream per Portal pod carries every bell                                                                                                                                                                                    |

The internal permissions each machine role holds are listed in the
[permission reference](./permission-reference.md#internal-permissions). No person holds a machine role, and that is not
a label: each grants at least one internal permission, which makes the role `IsMachineOnly`. A person cannot be
assigned it, and Identity would withhold those permissions from a person anyway.

A built-in role's permission set is reconciled on every start. The API refuses every command on a built-in role,
an authorization decision made in the Application layer, so a copy that drifted from `BuiltInRoles` could not be
corrected through the API. The aggregate itself refuses only renaming, archiving and adding or removing a single
permission. That is what lets the start replace the permission set and the description.

One group is also seeded: `Platform`, at `00000000-0000-0000-0000-000000000600`. It owns what the
platform seeds for itself — the built-in guardrails in [Governance](../governance/README.md) and the default
placement rule in [Delivery](../delivery/README.md) — which need an owner row before they can exist, because
every owned aggregate points at a Group through a restricted foreign key.

The bootstrap administrator is its first member. Holding every permission a person may is not reach (ADR006), so without
the membership the one account a fresh installation signs in as could change none of the guardrails or the
placement rule the group owns.

Unlike the roles, the group is written once and then left alone. It is an ordinary editable thing, so
renaming it or changing its members — the administrator included — is a change an operator is allowed to
keep.

---

← [Organization — Domain Model](./README.md) · [Domain index](../README.md) · [Organization — Lifecycle](./lifecycle.md) →
