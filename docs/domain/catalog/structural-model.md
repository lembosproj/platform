# Catalog — Structural Model

```mermaid
graph TD
    BusinessDomain["BusinessDomain"]
    SoftwareSystem["SoftwareSystem"]
    Component["Component"]
    Api["Api"]
    ApiSpecVersion["ApiSpecVersion"]
    Resource["Resource"]
    WorkloadInstance["WorkloadInstance<br/>(Delivery)"]
    InstanceSpec["InstanceSpec<br/>(Delivery)"]
    Blueprint["Blueprint<br/>(Infrastructure)"]

    BusinessDomain -->|"optional parent of"| BusinessDomain
    BusinessDomain -->|"optional parent of"| SoftwareSystem
    SoftwareSystem -->|"owns"| Component
    SoftwareSystem -->|"optionally owns"| Api
    SoftwareSystem -->|"owns"| Resource
    Component -->|"optional parent of"| Component
    Api -->|"owns"| ApiSpecVersion

    Component -.->|"CatalogDependency: provides / consumes"| Api
    Component -.->|"CatalogDependency: depends on"| Component
    Component -.->|"CatalogDependency: depends on"| Resource
    Resource -.->|"CatalogDependency: depends on"| Resource

    Component -.->|"typed by (required)"| Blueprint
    Resource -.->|"typed by (required)"| Blueprint
    Component -.->|"boundary ref"| WorkloadInstance
    Component -.->|"boundary ref"| InstanceSpec
    Resource -.->|"boundary ref"| InstanceSpec
    Resource -.->|"boundary ref"| WorkloadInstance
```

Dependency edges are dashed because they are `CatalogDependency` value objects holding an `EntityRef`,
not navigations. An aggregate root is the only thing outside code may hold, so loading a Component
must not drag other aggregates in with it.

An edge is written on the dependent alone: a component says what it consumes and runs on, a resource what it
needs provisioned first. Nothing is written on the target, so the other direction — who uses this resource, who
provides or consumes this API — is read back from every dependent's declaration (`ICatalogDependentReadStore`)
and served as `dependents` on the target. One place the edge lives, two directions it is read in.

`CatalogDependency` validates that the type and the target agree: only an Api can be provided or
consumed, only a Component or Resource can be depended on. A Resource may depend only on other
Resources, since it is not code and cannot consume a contract.

---

← [Catalog — Domain Model](./README.md) · [Domain index](../README.md) · [Catalog — Lifecycle](./lifecycle.md) →
