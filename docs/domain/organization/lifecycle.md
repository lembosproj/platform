# Organization — Lifecycle

## User

```mermaid
stateDiagram-v2
    [*] --> Invited: administrator invites
    Invited --> Active: Activate
    Invited --> Archived: Archive
    Active --> Archived: Archive
    Archived --> Active: Restore
    note right of Active
        CreateSelfRegistered starts
        here directly, skipping Invited
    end note
```

`Archive` and `Restore` both reject `modifiedById == Id`, checked inside the domain method rather
than left to the caller: a user must not be able to lock themselves out, and — more importantly — must
not be able to restore themselves after an administrator archived them for cause.

`Activate` requires the User to be `Invited`. It is not a general-purpose "set Active".

An invitation link is good for a day while its person is invited (see
[Behaviors](./behaviors.md#invite-a-user)). Identity takes a link only for an account still invited, so archiving the
person makes it useless, and restoring them makes them Active, past the point of accepting one.

`PrincipalStatus` is shared by both types, because status gates the same thing for both: whether the
principal may act. `Invited` is meaningful only for a person — a machine has nobody to accept on its
behalf — and that is a guard rather than a type distinction, because table-per-hierarchy stores one
column for every type.

## ServiceAccount

```mermaid
stateDiagram-v2
    [*] --> Active: created
    Active --> Archived: Archive
    Archived --> Active: Restore
```

Active on creation: there is no invitation to accept. Only an account a team owns moves at all: one the
platform declares refuses `Archive`, because the seeder would recreate it Active on the next start and the
two services would disagree about whether it may act until then; it is retired by removing its declaration.
The platform's own principal additionally refuses `Archive` outright — archiving it would leave every
subsequent background write with no author, and the foreign key would reject the insert rather than degrade.

An owned account's key set has a lifecycle of its own beside its status:

```mermaid
stateDiagram-v2
    [*] --> Pending: CreateOwned
    Pending --> Pending: AddKey / RemoveKey
    Pending --> Provisioned: ConfirmProvisioned (matching CredentialIssuedAt)
    Provisioned --> Pending: AddKey / RemoveKey
```

`Keys` is public material, so nothing secret is held. `Pending` means Identity's last confirmation predates the last
change to the set, and a token request signed with a new key is refused until the identity sync lands. Every change
stamps `CredentialIssuedAt`, and `ConfirmProvisioned` is keyed on that stamp: a key change that lands while the sync
is running stays pending for the next sync, and a repeated confirmation changes nothing.

A key is a public key only — a private key is refused rather than reduced to its public half — and its id is its
thumbprint, so the same key uploaded twice is one key. An account holds at most five. `RemoveKey` refuses the last key
of an account still in service, so rotation is add, switch, remove; an archived account may drop to none.

Two flags shape what an account may do:

| Flag                 | Meaning                                                                                                                                                                                                        |
|----------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `HasUnboundedReach`  | Reaches every owner regardless of the scope grant. Set only on the platform's own seeded principal, and reachable only through `CreatePlatform`.                                                               |
| `RequiresDelegation` | May act *only* on behalf of a user. What makes an agent an agent — the token endpoint refuses a `client_credentials` request from such an account, so every action stays attributable to whoever asked for it. |

`HasUnboundedReach` is the single remaining authorization bypass, and it bypasses **reach only**. The
platform holds the administrator role explicitly rather than being waved past the permission layer, so its
authority is enumerable and a permission can be taken away from it.

## Group and Role

```mermaid
stateDiagram-v2
    [*] --> Active
    Active --> Archived: Archive
    Archived --> Active: Restore
```

Built-in Roles cannot be archived — `Role.Archive` throws on `IsBuiltIn` before it even checks status.

## Notification

```mermaid
stateDiagram-v2
    [*] --> Unread: Raise
    Unread --> Read: MarkRead
    Read --> Unread: MarkUnread
    Unread --> Settled: Settle
    Read --> Settled: Settle
    Settled --> Unread: Reraise
    Read --> Unread: Reraise
```

Raised by the delivery of an event, never by a person. Settling counts as read — nothing is left for its recipient to
do — and keeps saying how it ended. The same scope raised again brings the entry back unread and open. Nothing
removes one yet.

## NotificationDestination

```mermaid
stateDiagram-v2
    [*] --> Connected: PersonalEmail
    [*] --> Pending: ForPerson (Slack, Teams) / ForGroup
    Pending --> Pending: RequestCode / IssueCode
    Pending --> Connected: Connect (the code sent, before it expires)
    Pending --> [*]: Remove
    Connected --> [*]: Remove
```

`Pause` and `Resume` set a flag beside this state rather than a state of their own. Only a connected destination that
is not paused is owed anything. A person's own email starts connected, its address
being their account's; their Slack and Teams wait for their code, as a group's address does. A code posted in Slack or
Teams is recorded where it went (`RecordCodePost`), and its post is edited once it is spent: connected, or replaced by a
newer one. Removing one deletes the row; its
deliveries are kept, and a send still owed for one is read as owing nothing.

## NotificationDelivery

```mermaid
stateDiagram-v2
    [*] --> Pending: owed
    Pending --> Sent: Record(Sent)
    Pending --> Failed: Record(Failed)
    Failed --> Sent: Record(Sent)
    Pending --> Skipped: Record(Skipped)
```

Sent and Skipped are final: an outcome reported again, by an activity delivered twice, changes nothing. Settling is
not a state of its own: the answer is kept beside whatever the status is, and a delivery already posted in Slack or
Teams is edited to say it; one sent later goes out answered.

---

← [Organization — Structural Model](./structural-model.md) · [Domain index](../README.md) · [Organization — Behaviors](./behaviors.md) →
