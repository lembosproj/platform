# Lembos Enhancement Proposals (LEPs)

A Lembos Enhancement Proposal (LEP) proposes a change to Lembos, or holds a design that is agreed and not yet built.
Use one for a larger change whose design should be agreed before the code, and that will take several pull requests.
A small change needs no LEP.

## Current LEPs

| LEP                                                    | Title                                                                                      | Status          |
|--------------------------------------------------------|--------------------------------------------------------------------------------------------|-----------------|
| [0001](./0001-deferred-capability-register/README.md)  | Deferred Capability Register — what was deliberately not built, and what would change that | `deferred`      |
| [0002](./0002-catalog-documentation/README.md)         | Documentation for Catalog Entities — read again when a pipeline says its ref was pushed to | `implementable` |
| [0003](./0003-moving-an-environment/README.md)         | Moving an Environment — one guided move, a rebuild in one step, one next step per run      | `implementable` |
| [0004](./0004-agents-as-callers/README.md)             | Agents as Callers — agents that propose for a person, the platform deciding and applying   | `implementable` |

**When a LEP's work is built, the decision moves into an ADR** and the LEP's section is removed. LEPs hold
only what is not yet true; [ADRs](../docs/architecture-decisions/README.md) hold what is. Code cites ADRs,
never LEPs.

## How to propose one

1. Open an issue that describes the idea, so the maintainers can say whether the work is worth taking up.
1. Copy the [LEP template](./NNNN-template/) directory as `leps/NNNN-short-descriptive-title`, where `NNNN` is the
   next free number padded with zeroes.
1. Fill in the YAML metadata and as much of the template as you can.
1. Open a pull request titled "LEP: &lt;title&gt;". Agree the goals first; the details can follow in review.
1. The maintainers review it. Merging it means the LEP is approved for implementation and has an owner.

While the LEP's pull request is open, its owner may open separate pull requests for experimental work that helps the
design. If the LEP is rejected, that work should be removed.

## LEP metadata

Each LEP starts with a YAML block:

| Field             | Description                                                                         |
|-------------------|-------------------------------------------------------------------------------------|
| **title**         | The title in plain language. It is also used in the folder name.                    |
| **status**        | One of the values in [LEP status](#lep-status).                                     |
| **authors**       | The GitHub IDs of the authors.                                                      |
| **owners**        | The GitHub IDs of the people responsible for building it. Required to be approved.  |
| **project-areas** | `core-maintainers`.                                                                 |
| **creation-date** | The `yyyy-mm-dd` date the LEP was first submitted in a pull request.                |

## LEP status

- `implementable`: approved for implementation by the maintainers. It may be updated with what the implementation
  finds; a significant change to an approved design is a new LEP.
- `deferred`: approved, but nobody is working on it. Anyone may move it back to `implementable`.
- `rejected`: not going forward. It is kept as a record.

A LEP whose work is built does not need an `implemented` state: its decision moves into an ADR, and the LEP is removed.

## Prior art

The LEP process is based on the [Kubernetes Enhancement Proposal (KEP) process](https://github.com/kubernetes/enhancements/blob/master/keps/README.md).
