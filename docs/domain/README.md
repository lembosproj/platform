# Domain Model

The Orchestrator is partitioned into six modules. Each one is an invariant boundary: aggregates
inside a module enforce rules over each other, and anything across a boundary is referenced by
`EntityRef` rather than navigated to.

These documents describe **the model as it stands**. They change when the code changes. *Why* the
model is shaped this way is recorded separately, in the
[Architecture Decision Records](../architecture-decisions/README.md) — chiefly
[ADR003](../architecture-decisions/adr003-domain-modeling.md) for the building blocks,
[ADR004](../architecture-decisions/adr004-versioned-building-blocks.md) for versioning, and
[ADR005](../architecture-decisions/adr005-delivery-model.md) for the
four-phase delivery model.

---

## The modules

Read in this order: what software exists, what it is delivered with, how it gets there, whether it
may, who is involved, and what the platform does on its own.

| Module                                       | Answers                                         | Holds                                                                                                        |
|----------------------------------------------|-------------------------------------------------|--------------------------------------------------------------------------------------------------------------|
| [Catalog](./catalog/README.md)               | What software exists, and how is it related?    | `BusinessDomain`, `SoftwareSystem`, `Component`, `Api`, `Resource`                                           |
| [Infrastructure](./infrastructure/README.md) | What is it delivered *with*?                    | `Blueprint`, `ExecutionTarget`, `Credential`, `SourceInterface`, `Artifact`                                  |
| [Delivery](./delivery/README.md)             | How does a declaration become running software? | `InstanceSpec`, `Environment`, `PlacementRule`, `EnvironmentInstance`, `WorkloadInstance`, `StateFile`       |
| [Governance](./governance/README.md)         | Should this happen?                             | `Policy`, `AuditLog`                                                                                         |
| [Organization](./organization/README.md)     | Who is involved, and what may they do?          | `User`, `ServiceAccount`, `Group`, `Role`, `Notification`, `NotificationDestination`, `NotificationDelivery` |
| [Automation](./automation/README.md)         | What does the platform do on its own?           | `Workflow`, `GroupExecution`, `Webhook`, `WebhookDelivery`                                                   |

Catalog is **purely definitional** — it records declarations, never runtime facts. That boundary is
what lets one component run different versions in different places, with the per-environment truth
living on Delivery's `WorkloadInstance`.

---

## How each module is documented

Every module has the same four pages, so the same question is always in the same place.

| Page               | Contains                                                               |
|--------------------|------------------------------------------------------------------------|
| `README`           | What the module is for, and its ubiquitous language                    |
| `structural-model` | The aggregates, their fields, and the references between them          |
| `lifecycle`        | How each aggregate is created, versioned, and retired                  |
| `behaviors`        | What the aggregates *do* — the methods and the invariants they enforce |

Delivery adds a [domain event catalog](./delivery/domain-events.md), and Organization a
[permission reference](./organization/permission-reference.md). Each page links to the previous and the next, from
[Catalog](./catalog/README.md) to [Automation's behaviors](./automation/behaviors.md).

---

## Related

- [Architecture Decision Records](../architecture-decisions/README.md) — why the model is shaped
  this way.
- [What Lembos Does](../features.md) — the capabilities this model carries, feature by feature.
- [LEPs](../../leps/) — proposed changes not yet decided.

---

[Catalog — Domain Model](./catalog/README.md) →
