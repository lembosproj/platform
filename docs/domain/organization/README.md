# Organization — Domain Model

Building blocks are decided in [ADR003](../../architecture-decisions/adr003-domain-modeling.md), and the
three-layer authorization model in
[ADR006](../../architecture-decisions/adr006-three-layer-authorization.md).

This document describes the model as it stands. It changes when the code changes.

---

## What this module is for

Organization answers *who is involved and what may they do*. It holds the platform's people, the teams
they belong to, and the permissions those teams confer.

It supplies two of the three authorization layers. `Permission` answers whether a principal may do a
class of thing at all; the `Group` hierarchy answers whether they reach a particular entity. The third
layer — conditions on facts — belongs to [Governance](../governance/README.md).

---

## Ubiquitous language

| Term                        | Meaning                                                                                                                                                                                                                                                      |
|-----------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| **Principal**               | Anything that can act and be recorded as having acted. The supertype of User and ServiceAccount, and what every audit reference points at. Carries name, status and roles.                                                                                   |
| **User**                    | A person who interacts with the platform. Shares an identifier with their Identity Server account, so a token's `sub` resolves here.                                                                                                                         |
| **ServiceAccount**          | A machine — the platform's own background work, a CI integration, an agent. Holds roles like a person; never a member of a Group. A team's machine is owned by a Group and carries a credential the platform mints; the platform's own are declared in code. |
| **Group**                   | An organizational unit — team, department, project. Hierarchical, and the accountable owner of entities in every other Module.                                                                                                                               |
| **Role**                    | A named collection of permissions. Roles are display containers; enforcement is always by permission claim, never by role name.                                                                                                                              |
| **Permission**              | `Lembos.Core.Authorization.Permission` — one platform permission, `{Scope, Resource, Action}`, from a closed set: only the declared instances exist.                                                                                                         |
| **Built-in Role**           | Seeded on startup with a well-known id and reconciled on every start: Viewer, Contributor, Maintainer and Administrator for people, and five machine-only roles for the platform's own accounts. Cannot be renamed or archived.                              |
| **Owner (Group)**           | The Group accountable for an entity. Every entity in every other Module has one.                                                                                                                                                                             |
| **OwnershipAuthority**      | The stateless domain service that decides whether a principal reaches an entity through the Group hierarchy.                                                                                                                                                 |
| **Scope grant**             | The named Group subtrees a ServiceAccount may reach. An explicit grant, not membership — it does not move when teams are reorganised.                                                                                                                        |
| **Delegation**              | A ServiceAccount acting on behalf of a User. The resulting authority is the intersection of both, never the union and never simply the user's.                                                                                                               |
| **Notification**            | One person's inbox entry: a question put to them or a failure they answer for, per scope, raised by an event and settled by the event that answers it (ADR019).                                                                                              |
| **NotificationDestination** | Somewhere notifications go besides the inbox: a person's own email, or a group's address connected by the code sent to it.                                                                                                                                   |
| **NotificationDelivery**    | One notification owed to one destination, sent by the Worker, and how that went.                                                                                                                                                                             |

### Group carries authority

A Group is the accountable owner of entities across the platform, and its position in the hierarchy
determines reach: membership of a group grants reach over everything owned by that group **and by its
descendants**.

That makes group structure a security-relevant decision rather than a reporting-line one. A broad
parent group is a broad grant.

---

← [Governance — Behaviors](../governance/behaviors.md) · [Domain index](../README.md) · [Organization — Structural Model](./structural-model.md) →
