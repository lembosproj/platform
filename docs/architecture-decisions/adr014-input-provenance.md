---
id: adr-014
title: "ADR014: Input Provenance"
# prettier-ignore
description: Architecture Decision Record (ADR) for how a blueprint version declares its inputs and outputs as rows — who supplies each input and what the blueprint answers itself, over a closed reference vocabulary — how each side's values, configuration among them, are checked against them, and how a secret is answered by reference.
---

## Context

[ADR004](./adr004-versioned-building-blocks.md) settles that a blueprint version is immutable once
published and is what something pins, and [ADR005](./adr005-delivery-model.md) that a spec is the developer's
declaration and an environment the platform's. A blueprint version declares what its module takes and
what it returns.

What a type alone does **not** say is *who supplies each input*. A chart needing `replicas`,
`sizeClass`, `region` and `dbEndpoint` takes four inputs of the same standing, and nothing distinguishes
the one a developer types from the one a platform team sets per environment from the one that is read out
of a dependency.

Without that, every authoring screen has to hard-code a field list — which means a blueprint wanting a
cron schedule and no ports cannot be authored without a code change, and the two sides of the platform
cannot be shown only what they own.

There is a second, related gap. Even once a side is named, **a value is not always a literal.** A
`dbEndpoint` is whatever the database resource published; an image tag is the artifact's; a namespace is
a projection of the component and the slot. Modelling only literals pushes all of that into free-form
strings that nothing validates and nothing can traverse.

Three things are in tension throughout.

**Checkability versus expressiveness.** A general expression language would express anything, and would
move the first honest error from publish time — where an author is looking at what they wrote — to
deployment time, where somebody else is looking at a failed rollout.

**Where an obligation lands.** Naming a side to supply a value places work on that side. The two sides
are not symmetric in how much that costs.

**One grammar, one home.** The values a spec or an environment supplies are rows, stored so a reference
can be found by an indexed lookup. What a blueprint declares about the same inputs has to be as
queryable, and as checkable when it is written.

## Decision

### A blueprint version declares its inputs and outputs as rows

The tool that builds each level holds two collections, `Inputs` and `Outputs`, in the order an author reads them,
frozen with the rest of the version's content when it is published ([ADR004](./adr004-versioned-building-blocks.md)).
The level is the tool holding a row — a workload's version's one tool; an environment blueprint's `Tool` for its
foundation, and `SlotTool` for what it builds per slot — so a row carries no level, and is named by its name within it.
What the level takes and returns is what its artifact takes and returns, which is why the rows sit on the tool: a slot
level that goes takes its rows with it, and a tool rebuilt — another build pinned, another source — carries them.

An `InputDefinition` is one top-level input, named uniquely within its level: a JSON Schema fragment for its type,
whether it is required, its description, the default the module uses when nothing is sent (shown to authors, never
sent), its bindings (below) and its limits (below).

An `OutputDefinition` is one output: its name, type, description, and its `OutputSource` — a record per source (ADR003):
one the tool publishes itself; one the platform reads after the apply, by a reference, a template, a secret or a field
of an object a chart installed (`ExtractOutput`); or one each environment built from an environment blueprint declares
on its environment version rather than any tool producing it. Whether it is sensitive is its source's to say: a module
says it of its own outputs, a blueprint promises it of one each environment declares, a secret is one, and a reference
or a template never is.

Rows rather than a schema document, because every reader needs one input at a time — an editor renders
one, a value is checked against one, the resolver answers one — and a document parsed on every read is
the one representation of provenance that cannot be queried. **Only one input's type stays JSON**: a type
nests objects, arrays and enums without bound, and a type language rebuilt as columns would be JSON Schema
again. A keyword spanning inputs at the root — `allOf`, `dependentRequired` — cannot be expressed, and
nothing here needs one: the module enforces such a rule, at plan time.

### A type is JSON Schema, offered in its tool's words

Types stay stored and validated as JSON Schema whatever the tool, and the tables keep its neutral wording ("set of
string"). A value that may be null is a type that takes null — `["string", "null"]` — rather than a flag beside it,
since the name is always there and only its value may not be. A row's sheet offers the types of the level's tool in its
words: a module's are Terraform's (`bool`, `list`, `tuple`, one `number`), a chart's JSON Schema's. Neither asks an
author to write a schema as JSON. A type only JSON Schema says, read from the tool, keeps it.

A level's contract is written a row at a time, in its tables and their sheets, never as a document. A document per
tool would be a second editor of the same rows, with a grammar, checks and problems of its own, for little the table
and the import do not already do ([LEP0001](../../leps/0001-deferred-capability-register/README.md)).

### A blueprint narrows the tool's type with limits beside it

A type is the tool's: the import reads it, and it says what the module or chart accepts. A blueprint may accept less —
at most 20 replicas, a size of `small` or `medium`, a name of 3 to 20 characters. Written into the type, that would be
undone by the next import, and the type would no longer say what the tool takes. So an input holds its `Limits` beside
its type. Each limit names a place — the input itself, a member's path, or `[]` for a list's items — one keyword from a
closed set of JSON Schema's validation keywords (`LimitKeyword`), and its value as JSON.

Values are checked against `CheckedTypeSchema`: the type with each limit written in at its place. The spec and
environment forms are built from it too, so they offer the narrowed type and check a value against it as it is typed.

**A limit only narrows.** It is refused where it would widen what the type says (a maximum above the type's own), where
the type has no such place, where the place's type does not take it (a length on a number), where the type already
holds a pattern there, where an allowed value is one the type refuses, and where a place's limits leave a range no
value fits. An import keeps every limit its new type still takes and lets the others go, as it does a provider for a
place that is gone.

`format` and an object's extra keys are not offered. JSON Schema treats a format as a note that a checker may ignore,
and which keys an object takes is the tool's to say.

### A blueprint declares a provider per place, and it is a provider, not an owner

`Spec` or `Environment` names the side permitted to supply an input, or one member of it. Two values,
because those are the only two that author anything: the developer in a spec version, and the platform in an
environment version.

A blueprint naming `Spec` for `sizeClass` is not claiming the developer owns what a size class *means* —
the module does. It says the developer is the side permitted to answer. Naming it ownership invited the
reading that a spec-supplied input is a spec-shaped concept, which is how an environment-specific value
ends up in an environment-agnostic place.

### The provider sits beside the answer, at every place

Both are columns of one binding, because they answer one question together — *where does this value come
from?* — and a binding is for the whole input or for one member path of it:

| A binding carries | Who may supply it                          |
|-------------------|--------------------------------------------|
| A provider alone  | That side, and it must                     |
| An answer alone   | Nobody — the author never learns it exists |
| Both              | That side, if they want to                 |
| Neither           | Refused when the row is written            |

That third combination is why this is not an enum of sources: an enum pins each input to one source
forever and leaves no way to say that a side may move what the blueprint answers by default.

**Each member is its own place.** An input is often partly the platform's and partly the developer's — the
image a release names, and how it is pulled — so the provider sits on the member, not the input.

- An object bound member by member has no provider of its own: whose it is follows from its members. Editors show it
  as the input's *owner* — who has to act, not who owns what the value means: *User* where every place is the spec's,
  *Platform* where none is, and *Combined* where both are. Each place keeps its own provider, because *Platform*
  covers both a fixed answer and an obligation on every environment version.
- An input is bound whole or member by member, never both. A member nothing binds is the module's own default; an
  input binding nothing is refused.
- The editor binds an object that names its members member by member — each the spec's until said otherwise — unless
  the blueprint answers it whole.

An answer's shape must be able to be its place's value: a template makes a string, and the derivation and a
secret make an object, so each is refused where the place's type names no `string` or no `object`.

A side writing a value is held to the places it provides. A value inside a bound place is that place's; an
object written whole is judged by the members it holds, so a spec may write `image` as `{"pullPolicy":
"Always"}` and not as `{"tag": "v2"}`. A spec or environment form asks only for its own members.

`kubernetes/service`, as rows — a component blueprint's, so its one tool's; the type detail elided. The provider
column names the side of an input bound whole, and for one bound member by member, whose its members are; each member
names its own side, and its answer after `←`:

| Input         | Provider | Where each place comes from                                                                                                                                                                          |
|---------------|----------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `lembos`      | Platform | `component` ← `component.qualifiedName`; `environment` ← `environment.name`; `stamp` ← `environment.slot.name`                                                                                       |
| `image`       | Combined | `repository` ← `artifact.repository`; `tag` ← `artifact.tag`; `digest` ← `artifact.digest`; `pullPolicy` Spec                                                                                        |
| `config`      | `Spec`   | —                                                                                                                                                                                                    |
| `replicas`    | `Spec`   | —                                                                                                                                                                                                    |
| `ports`       | `Spec`   | —                                                                                                                                                                                                    |
| `autoscaling` | User     | `enabled` Spec; `minReplicas` Spec; `maxReplicas` Spec; `targetCPUUtilizationPercentage` Spec                                                                                                        |
| `sizeClass`   | `Spec`   | ← `environment.outputs.tier`                                                                                                                                                                         |
| `ingress`     | User     | `enabled` Spec; `className` Spec ← `environment.outputs.ingressClass`; `host` Spec ← `{{ component.name }}-{{ environment.slot.name }}.{{ environment.outputs.ingress_domain }}`; `annotations` Spec |

No input is left to the environment: everything this chart needs from where it runs is read from the
context or from `environment.outputs.*` — which it may read because its version names the landing zone it
runs on — so a new environment owes it nothing. A test parses this example and fails if the platform would
refuse it.

### `Environment` is a provider of environment blueprints only

A spec belongs to one component and reads one blueprint, so an obligation placed on it lands on someone
who already knows the blueprint exists. An environment serves a catalogue that grows without asking it, so
an obligation placed on it by a component would land on people who have never heard of the component —
**N blueprints × M environments**.

So a component or resource blueprint cannot leave an input to the environment: the aggregate refuses it
when the row is written, when a provider is set, and at publish for content copied from an older version.
What differs per destination is a fact the destination promises, read as `environment.outputs.*` or
`environment.slot.dimensions.*`, or a fact the context carries. Setup that varies by stage — what `small`
concretely means for this Postgres in production — is the module's own decision, taken from
`environment.stage`; the platform maps no values per environment.

An environment version answers **its own blueprint's** environment inputs: its values answer the foundation, and each
slot's values answer the slot level that slot builds. It also declares every output its blueprint leaves to it
(`Declared`) — the foundation's once, the slot level's for every slot — and publishing refuses one left undeclared, and
a slot that does not carry every dimension the blueprint requires. The version's value holds for every slot; a slot may
publish its own instead, which wins for what runs in that slot — a payment provider per country. Nothing may be
declared, by the version or a slot, under a name the blueprint's tool publishes: the tool's value wins, so the
declaration would answer only until the first build and then silently stop being read. A name the blueprint does not
publish at all stays declarable — that is how an environment offers a fact another blueprint reads. An environment
version names the environment blueprint version it is built from; publishing refuses one that names none, because that
blueprint is what promises the outputs everything placed there reads.

### Each side's values are checked against the rows when it publishes

A spec version's values, and each environment's overrides, are checked by `IInstanceSpecInputValidator`; an
environment version's, by the environment publish. Both refuse a value that names no input at its level,
fills a place the blueprint answers and opens to nobody, one it opened to another side, or one nothing binds,
or is a literal its type or one of its limits refuses, or a secret where its type admits no object.
A spec is additionally refused a literal where the blueprint reads something that varies per environment
and the type does not close the values — it would pin one environment's answer into a declaration meant to
hold for all of them. An environment version is not: it is one environment's answer.

**A required input nothing answers is refused**, on both sides. Each is the only place its inputs are
answered, so a gap is a plan that fails in front of whoever deploys next. A blueprint default answers an
input. For an environment's slot level, so does a slot dimension of the same name, which the resolver passes
through — never for its foundation, which is built once for every slot; for a spec, so does an override
in every environment its intent names.

Drafts are exempt from all of it: a draft resolves nothing, and refusing to save a half-written one would
stop an author on the way to a shape that is fine.

### Values are expressed over a closed vocabulary

A value is a literal, a **reference** into one of a closed set of scopes, a **template** interpolating
those, a named **derivation** for the few that are a projection rather than a value — a slot's dimensions
as one map — or a **secret**, a pointer into a vault (below). The scopes are:

- `Dependency`, `Artifact`, `Context` and environment outputs, which any value may read;
- `Values`, which only an output mapping of a tool with no outputs of its own may read;
- `Outputs`, what the level generating a target produced itself, which only that target's connection mapping may read
  ([ADR011](./adr011-execution-targets.md)).

Closing the set is the point: a reference that is wrong is refused when the row is written, rather than
discovered at deployment. Adding a name is a platform change, reviewed as one — the right friction for
vocabulary every blueprint author reads as a promise. Which names a blueprint of a given type may read at a
given level is one definition, `ValueVocabulary.For`: the `valueVocabulary` query publishes it, an editor
offers only it, and the aggregate refuses a row reading anything else — `resource.*` on a component,
`environment.outputs.*` at an environment blueprint's foundation, which publishes them rather than reads them.

### A blueprint reads only names that exist wherever it lands

A blueprint is written once for every destination it may land in. Most names it reads are the platform's and
exist wherever it lands. Two sorts of name are defined by somebody else, per destination: a slot's dimensions, whose keys
each environment version picks, and an environment's outputs. Read as open names, either resolves in one
destination and not the next, and where it does not the resolver leaves the value out and the module's
default stands — a silent gap in a blueprint nobody wrote for that destination.

So a blueprint reads a name somebody else defines only through a contract that promises it everywhere the
version can land (below): `environment.outputs.<name>` that every environment blueprint it runs on publishes,
and `environment.slot.dimensions.<key>` that every one of them requires of every slot. A version naming no
environment blueprint reads neither. Spec and environment versions are written for specific environments,
and read both by any name.

The platform's own names materialise wherever their root does. A name that may be absent where its root is
present — a target's region, which a target does not state — is not in the vocabulary; where work lands is a
dimension or an output. `spec.version` is the one name some work lacks: a placement made by hand has no spec. The
vocabulary reports it as not always resolvable, so it is offered one input at a time and never applied in bulk.

### The Orchestrator answers the vocabulary, once

One resolver, `InputResolver` in the domain, answers every value, and one builder gathers the facts it reads
from. It runs at two moments:

- **When a spec version is applied**, a placement resolves the spec's values for its slot and holds them on
  its desired state.
- **When an instance step group is prepared**, its module inputs are the blueprint's answers laid over what was
  supplied — the placement's values for a component or resource, the environment version's for the
  foundation, the slot's for the slot level. A closed answer stands over anything supplied; an
  answer the blueprint opened to a side is a default, and what that side supplied stands over it. Objects
  merge member by member. A version declaring no inputs gets the few arguments its type of module takes.

The execution plane asks for a group's inputs (`instanceInputs`) rather than resolving them: the vocabulary is
this ADR's promise, and a second implementation of it is a second place for a name to mean something
different. The group accepts no inputs from its caller. Its first step works them out once and keeps them in its report,
so both halves call the module with the same values and the deployment records what it was applied with
([ADR012](./adr012-workflows.md)). No secret value is among them: a secret is its reference, and an output its tool
marked sensitive is left out of what a reference reads.

A reference that cannot be read yet — an output not published, a dependency not built — leaves its value
out and is reported, rather than sent empty, so the module names the argument it is missing. A template with
any hole unfilled is left out whole.

### A tool with no outputs declares them over the same vocabulary

Helm publishes nothing a consumer could read, so a chart's version reads each output it declares from exactly
one of a reference, a template, or a secret:

| Output     | Source      | Reads                                                   |
|------------|-------------|---------------------------------------------------------|
| `host`     | `Template`  | `{{ release.name }}-master.{{ release.namespace }}.svc` |
| `port`     | `Reference` | `values.master.service.port`                            |
| `password` | `Secret`    | the secret `{{ release.name }}`, key `redis-password`   |

Two roots exist for a chart's outputs only:

- `values.*`, a dotted path of plain names into what the chart ran with: the values the chart was sent, laid over the
  defaults its inputs declare as Helm lays them over its own, since a chart is sent only what something answered;
- `release.name` and `release.namespace`, the release the Orchestrator named.

An input cannot read either: it is part of the values, and the release is decided after every input is. Everything
else in the vocabulary reads as it does for an input.

`release.*` stays rather than being spelt from the context it is derived from: a chart names its objects after its
release, so a template reading `release.name` holds whatever rule names the release.

**An output may be read from an object the chart installed** — an ingress's address rather than a template of it, a
Service's cluster IP Kubernetes chose. An `ExtractOutput` names the object's API version and kind, its name (a literal
or a template over the output vocabulary) and the field as a plain JSONPath: members and list indexes, a name with dots
quoted (`.metadata.annotations['kubernetes.io/ingress.class']`), never a wildcard, a filter or recursion, which would
make a path match several fields or none depending on the object. Declarative and read-only: the Orchestrator works
out the name and parses the path, and the Worker gets the one object — in the release's namespace where its kind is
namespaced — walks the path and runs nothing an author wrote, which would hold the cluster's credentials and could not
be checked. A `Secret` is never read: its values would land in a deployment's record and every consumer's inputs, and
a `SecretOutput` hands out where it is instead. It is read once, after the chart's own tests have passed, in the status
step ([ADR012](./adr012-workflows.md)); the Orchestrator keeps what it reads only under the extract outputs the level
declares. A chart convention instead — a labelled `ConfigMap` the platform reads — was rejected: an undeclared contract
third-party charts never meet.

Checked when an output is written, against the tool its level has, and again at publish, since a draft may still
change its tool: every output of a chart is read after the apply, and a tool with outputs of its own reads none. A
secret is the whole secret or one key's value, and resolves to a reference — `{"secretRef": {namespace, name}}`, with
`key` for one key's value — never to a value. The resolver answers the outputs when the group reads them, so they are
recorded the same way a module's are. An output reading something the chart was not given is left out and reported,
not sent empty.

### Configuration is the spec's values, and there is deliberately no configuration scope

A component's settings — what a chart projects as environment variables — are an input like any other: a
blueprint names `Spec` as the provider of the place that takes them (`config`), and the spec writes them in its
layers, Common beneath each environment's beneath each slot's, a map merged member by member. So configuration
is typed, attributed to the layer that set each value, checked at publish, and pinned by the release that names
the spec version: it reaches an environment the way every other value does, through a release and the
promotion-time policies on its path ([ADR015](./adr015-releases.md)), and goes back with a rollback.

What differs per destination and is shared by every component there — a tracing endpoint, a log level — is a
fact the destination states: an output the environment version declares, which a spec reads by name as
`environment.outputs.<name>` and placement checks is answered (`EnvironmentFit`). Each component opts into it by
naming it; nothing arrives from a scope the spec never mentioned.

Configuration as an aggregate of its own — sets of values merged across system, component, environment and
slot layers, versioned apart from the spec — is rejected, for three reasons:

- **It moves under a pinned release.** Unless every layer's version is pinned by the release, the newest one
  applies at the next rollout, so a release that pins its spec version still deploys whatever configuration was
  published since, and a configuration change reaches production without a release, an approval or a rollback.
- **It is a second layering.** Spec values already layer by environment and slot, with a rule per input;
  free-form layers beside them are a second, unchecked way to say the same thing, and a value's layer cannot be
  told from the merged result.
- **Its environment layer is an obligation by the back door.** A platform team writing values into every
  component in an environment is the N × M coupling the rule above refuses a component placing on an
  environment, in the other direction and without a check.

A value is never read out of configuration by an expression: a configuration key is free-form and has no
owner who can be asked, so a reference into one could not be checked at publish. Configuration that has to
change apart from the spec — built and versioned on its own — arrives as an artifact a release names, read by
its repository and digest like an image, and never by key. It is not built; it is recorded in
[LEP0001](../../leps/0001-deferred-capability-register/README.md).

### A secret is answered by reference, never by value

A value or a blueprint's answer may be a **secret**: a vault path, a key, and optionally the vault version.
The path may interpolate the vocabulary — `secret/{{ environment.name }}/{{ component.name }}/db` — and its
holes are checked as a template's are, so a blueprint can state where its credential lives once, and a spec
writes one Common value that resolves per environment.

It resolves to a reference, `{"secretRef": {"vault": path, "key": key, "version": version}}`, the way a
`Secret` output does, and never to the value. The module mounts it — an external-secrets resource, a CSI
volume, a Terraform data source — so the secret reaches the workload without passing through the platform:
the Orchestrator, the Worker, a group's inputs and a plan an approver reads hold the pointer only, and
the platform needs no vault client to deploy. A pointer is not a secret, so it is stored and shown as written.

The version is optional. Without one the workload reads what is current, so a rotation is the vault's act and
does not wait for a release; a version is written where a rotation should travel with one. The reference is kept
as given, so what the work was told to read is exact either way.

The Worker fetching the value and passing it as a variable was rejected: it would need a vault client the
platform does not have, and the value would land in the tool's own state — a Terraform state file, a Helm
release secret — where the platform cannot keep it out.

### What a destination defines is a contract with the environment blueprints a version runs on

An organisation keeps a small, standard set of environment blueprints and designs them first; component and
resource blueprints are designed against them.

- **An environment blueprint's outputs are what it promises**, at both levels — a slot's instance carries
  the foundation's outputs beside its own, the slot's winning a name both publish. A `Declared` output
  is promised and answered by each environment version.
- **So are the dimensions it requires of every slot.** A version lists dimension keys — `region` — and
  publishing an environment version built from it refuses a slot that does not carry each one. Values stay a
  slot's strings; the key is what is promised. They are carried into the next draft like the outputs.
- **A component or resource version names the environment blueprints it runs on** — blueprints, not versions,
  so a landing zone's next release does not oblige every component to publish again. Naming none reads none of
  what they promise, and lands anywhere.
- **Naming them is what may be read.** `environment.outputs.<name>` may read only what every named blueprint
  publishes at its latest runnable version, and `environment.slot.dimensions.<key>` only what every one requires
  — the intersection, since a name only one promises would resolve in some environments and not others. A read
  outside it is refused when the row is written, when the set is named, and at publish; a whole value read
  into an input whose type admits nothing the output's does is refused too. The vocabulary query lists the
  contract's names, each always resolvable.
- **An environment blueprint's slot level reads its own contract**: the outputs its foundation
  publishes and the dimensions the version requires, held to them the same way, as is a target it generates
  per slot. Its foundation reads no dimension by key — it is shared by the slots it serves — and takes
  one instead as an input left to the environment, which each slot's dimension of that name answers.
- **A spec version's placement intent is the authoritative check**, held when the spec version publishes against
  the environment blueprint version each environment it names actually pins (`EnvironmentFit`). It refuses an
  environment whose blueprint the version does not name, or that does not answer an output or a dimension the version
  reads. The same check runs when an environment version
  is published, against everything standing there, so a landing zone that drops a name cannot strand a reader; the
  environment impact analysis names those readers before publishing. A placement is not checked again when it is
  made ([Negative](#negative)).
- **An environment blueprint version declares output fallbacks.** When a release renames or drops an output, it records
  what answers the old name: a literal, or `outputs.<name>` of an output it still publishes. Reading
  `environment.outputs.<name>` is a lookup — what the environment version declares, a slot's own declaration, what a
  level's deployment published, and only where none answers, the fallback. So the landing zone can move first, and a
  component published before the rename keeps resolving without being released again. A fallback on the reader's
  binding instead would oblige every reader to be released before its landing zone could move.
  A fallback belongs to the version, not to a level, so it never shadows a name either level publishes. It is
  resolved at lookup, carried into the next draft, and retired deliberately once the impact analysis lists no reader
  it still serves. A name only a fallback answers is not in the contract: new versions are written against what is
  published.

This is what lets `Environment` stay a provider of environment blueprints only: what differs per destination
is a fact the destination promises — a checked one — or the context carries.

### Each root is the thing it reads

| Root                                | Reads                                                                         |
|-------------------------------------|-------------------------------------------------------------------------------|
| `artifact.*`                        | The build a release names — a component's only                                |
| `component.*`, `resource.*`         | The subject being realised; a blueprint reads its own type's only             |
| `environment.*`                     | The environment — `name`, `namespace`, `qualifiedName`, `type`, `stage`       |
| `environment.slot.name`             | The slot this is realised in — not at an environment blueprint's foundation   |
| `environment.slot.dimensions.<key>` | One of the slot's dimensions — through the contract, for a blueprint          |
| `environment.outputs.<name>`        | What the environment publishes — through the contract, for a blueprint        |
| `target.*`                          | The execution target — `name`, `provider`, `type`, `supportsWorkloadIdentity` |
| `spec.version`                      | The tag of the spec version a placement was made by                           |
| `retention.snapshotBeforeDestroy`   | True on a resource's destroy whose retention asks for a snapshot              |
| `instance.marks`                    | The instance's marks as tags, for a module whose provider takes none (ADR005) |
| `release.*`, `values.*`             | For a chart's output only (above)                                             |

A slot is a property of its environment, and the environment's outputs sit beside it, so both are written
under `environment.`. Storage is unaffected by the spelling: a reference keeps its scope and a scope-relative
path.

### The dependency scope closes a modelling gap

A reference into a named catalogue entry's outputs is what lets two components share one database — which
the model could not otherwise express. It also makes two questions ordinary
queries: *may this resource be archived?* and *what breaks if this output changes?*

Dependency references are authored on a spec or environment version, never declared by a blueprint: a
blueprint cannot know which entry an author has in mind.

### Which instance a dependency is read from

A reference targets a **catalogue entry** — "the orders database" — but an instance is keyed
`(subject × environment × slot)`, and the two sides need not have the same shape. Until a binding is declared, one
rule decides: the dependency is read in the consumer's own slot when it stands there, else in the one slot of the
environment it stands in, from the completed apply that produced what stands there now. A dependency standing in
several slots and not this one is ambiguous, and its reference comes back unresolved rather than pointed at another
market's data. Only the subject's declared `DependsOn` edges are read, and an output its tool marked sensitive never
is — a reference copies what it reads into the consumer's recorded inputs, which is no place for one.

The rule is applied where a spec's values resolve: at placement, which writes them onto the instance a group reads,
and in the values a version view shows. A release's destination waits for the same instance to be built before it
places anything (ADR015), so the instance the check waits for and the one the deploy reads never differ; the one rule
is `DependencyBindingResolver`. Declaring the binding per reference, and refusing an ambiguous one at
publish, is designed and not built; it is recorded in
[LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery).

## Consequences

### Positive

- Authoring screens ask only for what their side owns, driven by the blueprint rather than a hard-coded
  field list. A blueprint wanting a cron schedule and no ports can say so.
- A wrong reference, or an input nobody could answer, is refused when it is written, in front of the person
  who wrote it; a value that does not fit its input, or a required input left empty, is refused at publish.
- Provenance is rows, so "which blueprints read `environment.outputs.tier`" is a query, and two people
  annotating different inputs do not overwrite each other.
- Infrastructure wiring between catalogue entries is a modelled edge rather than a copied string, so the
  dependency graph is traversable and archival is answerable.
- A blueprint can supply its own default and still let a side move it.
- Configuration is pinned by the release that ships it and attributed to the layer that set each value, and goes
  back with a rollback. No secret's value passes through the platform.
- No component or resource can place an obligation on every environment.
- No blueprint reads a name that can be missing where it lands: what the platform defines materialises wherever
  it lands, and what a destination defines is read only where a landing zone promises it.
- A component or resource designed against named landing zones reads only what they publish and require, is
  placed only where that is answered, and survives a landing zone renaming an output before it is released
  again. A landing zone's publish names the readers a change would strand before it strands them.

### Negative

- **A dependency's cardinality is checked at resolution, not at publish.** A reference that resolves to no instance,
  or to several, surfaces after its author has moved on
  ([LEP0001](../../leps/0001-deferred-capability-register/README.md#delivery)).
- **Work that walks no path does not wait for its dependency.** A consumer placed before its dependency is built
  reads the dependency's outputs only the next time it is placed, not when the build completes. A release waits
  (ADR015).
- **A closed vocabulary means platform changes for new names.** Every new thing a blueprint wants to read is a
  reviewed change to the vocabulary and a release, not something a blueprint author can do alone.
- **Reading what a destination defines takes two releases.** A blueprint that wants one more dimension or output
  waits for a landing zone release that requires or publishes it, and must name what it runs on.
- **The contract checks names, and types only loosely.** An output's type is compared with the input's only
  where both state a JSON `type` and the input reads the whole value; a template's hole is interpolated into a
  string whatever it holds, and an `enum` is not compared.
- **A fallback is an alias with no expiry.** Nothing retires one but a deliberate edit.
- **A value shared by components and owned by neither the platform nor one spec is repeated.** A constant one
  system's team owns is written in the Common layer of each of its specs.
- **Changing one setting is a spec version and a release**: a release walk for a one-line change.
- **A secret reaches a module only as a reference.** A module that can take nothing but a plain string cannot be
  given a secret by the platform; it has to mount one, or be changed to.
- **A provider beside an answer is easy to misread.** That a blueprint's answer is a *default* the named side
  may move, rather than a fixed one, is not obvious from the row. A provider per member makes a row longer.
- **An environment needs something of its own to build.** Every environment version names its blueprint version, so
  infrastructure somebody else built, with nothing for Lembos to build, is not an environment: a cluster somebody
  else runs is reached as a registered target.
- **Fit is checked when versions publish, not when an instance is placed.** A desired state set by hand that names a
  blueprint version other than the one its spec version pins is not checked again when it is placed.

---

← [ADR013: Observability](./adr013-observability.md) · [Index](./README.md) · [ADR015: Releases](./adr015-releases.md) →
