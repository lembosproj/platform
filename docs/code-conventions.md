# Code Conventions

The rule this codebase is held to, stated once so it does not have to be re-argued in review.

> **Code says what happens. A comment says why it happens that way, and only when that is not
> obvious from the code.**

The Orchestrator is the reference implementation of this rule: in `Lembos.Orchestrator.Domain`, each
inline comment earns its place. Everything below describes what that code already does.

---

## The test a comment has to pass

Before writing a comment, ask: **would a competent reader who understands the code still be
surprised?** If no, delete it. If yes, the comment explains the surprise.

In practice the comments that survive are the ones that record a decision — a road not taken, a
constraint from outside the file, a hazard that is not visible locally.

### Comments that earn their place

**A road not taken**, with the reason it was not taken:

```csharp
// Scoped rather than singleton: issuing a session makes a network call to STS, and holding one
// across requests would outlive the credential it was minted from.
```

**A constraint that lives somewhere else**, so the local code looks arbitrary without it:

```csharp
// Permissions are a converted column rather than a navigation, so they arrive with the row; the
// count is taken in memory rather than as a second query.
```

**A hazard the reader cannot see from here**:

```csharp
// Cleared before the write so a retry of a failed SaveChanges cannot duplicate the entries.
```

**A deliberate divergence from a sibling**, which otherwise reads as an inconsistency:

```csharp
// A diff that found nothing still installs. That is the difference from provisioning: a release
// whose manifest matches but whose pods do not is put right by upgrading.
```

### Comments that do not

**Restating the code.** The code already said this:

```csharp
// Retrieve the profile of the logged-in user.          ← delete
var user = await _userManager.GetUserAsync(User);
```

**Narrating the next statement.** If the sequence needs narration, the method needs extracting:

```csharp
// Build the authentication properties...               ← delete
// Add the claims that will be persisted in the tokens. ← delete
```

**Framework tutorial text.** Sample code from a library's documentation explains the library to
someone learning it. It does not explain *this* codebase, and it describes options this codebase did
not take:

```csharp
// Multiple strategies exist to handle OAuth 2.0/OpenID Connect callbacks, each with their
// pros and cons:
//   * Directly using the tokens to perform the necessary action(s) on behalf of the user...
```

Keep the one sentence that says which strategy *this* code uses and why. Delete the survey.

**Project template leftovers.** `// Add services to the container.` and
`// Configure the HTTP request pipeline.` came from `dotnet new`. They are not ours.

**Commented-out code.** Git remembers it. Delete it.

---

## Plain English, for every reader

Many of the people who read this code, its docs and its messages do not speak English as a first language. Write
names, comments, docs and error messages so that such a reader understands them on the first read, without a
dictionary. This applies to everything a person reads: identifiers, XML docs, `// Why:` lines, ADRs, domain docs,
GraphQL descriptions and the messages an exception carries to the Portal.

**Say it directly.** Name who does what. Prefer the active voice and one idea per sentence. A short list beats a long
sentence joined by dashes and semicolons.

```text
✗ Resolution at start, as the first step: what the tool works from is resolved as the group starts.
✓ The first step works out the configuration when the group starts: the target, the state and the providers.
```

**Do not leave out the words that carry the meaning.** Compressed phrasing reads well to the writer and is a puzzle
to everyone else.

```text
✗ What a run at the place acts on, whose runs it waits for none of.
✓ What a run at the place is about. The plan is refused while one of its runs is going.
```

**Use the common word.** Avoid idioms, wordplay and rare or literary words: *belt and braces*, *on its way out*,
*stands in for*, *henceforth*, *settle* where *end* will do. A technical term the domain defines is fine; a clever
synonym for it is not.

**A name says what the thing is or does.** Avoid a word whose everyday meaning differs from the one meant — a factory
called `Speculate` (to guess) for "make a plan that changes nothing" — and a bare noun that is also a verb or has a
second meaning (`Provisions`, `PlaceWork`). Prefer the longer name that needs no explanation:
`InstanceWorkflowStarter`, `InstanceFacts`, `StepReport.EmptyFor`.

**One word, one meaning** (ADR003). When a word already means one thing in this codebase, do not give it a second;
when two words name one thing, pick one.

**A type that is not the thing itself says its role.** A record that holds what a handler works from is not the
aggregate it loaded, and a service is not a noun of the domain. Name it for its role, with one of these suffixes:

| Suffix       | Means                                                         | Example                     |
|--------------|---------------------------------------------------------------|-----------------------------|
| `…Context`   | What a handler, activity or page loads to work on something   | `InstanceStepContext`       |
| `…Snapshot`  | What the backend read of something at one moment              | `InstanceStepGroupSnapshot` |
| `…View`      | What a Portal page reads of something, shaped for the page    | `SpecDeliveryView`          |
| `…Facts`     | The facts something is judged or worked out from              | `InstanceFacts`             |
| `…Resolver`  | Works something out from what it is given                     | `InstanceTargetResolver`    |
| `…Reader`    | Reads something; in the Domain, an aggregate's read side only | `DependencyOutputReader`    |
| `…Recorder`  | Writes or reports what happened                               | `StepTranscriptRecorder`    |
| `…Request`   | A payload that asks for work                                  | `CredentialCheckRequest`    |
| `…Requester` | The routine that asks for work                                | `SourceReadingRequester`    |
| `…Report`    | What something found                                          | `GeneratedTargetReport`     |
| `…Store`     | Keeps rows or bytes                                           | `IStateObjectStore`         |
| `…Issuer`    | Mints tokens or keys                                          | `IStateAccessTokenIssuer`   |
| `…Starter`   | Makes workflows and starts them                               | `InstanceWorkflowStarter`   |
| `…Check`     | Says whether something may go on                              | `InstanceBuildCheck`        |
| `…Outcome`   | What a command came to                                        | `PlacementOutcome`          |

- **A context loads itself.** It has a static `LoadAsync` that takes what it reads from; there is no `…Loader`.
- **Not `…State` as a role suffix**: state means Terraform state here. What was read at one moment is a snapshot in
  the backend and a view in the Portal. Domain concepts such as `DesiredState` keep their names.
- **Not `…Record`**: it reads as the C# keyword and as a stored row. What writes or reports is a recorder.

---

## Where the explanation goes

Not every explanation belongs in a comment. Size and audience decide.

| The thing being explained                           | Where it goes                                |
|-----------------------------------------------------|----------------------------------------------|
| Why this line, here                                 | Inline `//` comment                          |
| What a type is for, and the decisions baked into it | XML `<summary>` / `<remarks>` on the type    |
| What the model *is*                                 | [Domain module docs](./domain/README.md)     |
| Why the model is shaped that way                    | [An ADR](./architecture-decisions/README.md) |
| A change that is proposed, not decided              | [A LEP](../leps/)                            |

**A decision that outgrows its comment should be promoted, not expanded.** When a `<remarks>` block
starts arguing a position across several paragraphs, that argument is an ADR, and the comment should
become a sentence pointing at it. The reverse is also true: an ADR is not a substitute for saying,
at the line that depends on it, *which* decision this line is downstream of.

Cite ADRs by number in code — `see ADR007` or
`<see href="...adr007-execution-and-synchronization.md">ADR007</see>`. ADR numbers are stable
addresses and are never reassigned.

---

## XML documentation

Public types and members carry `<summary>` where the name does not fully carry the meaning. A
summary that restates the identifier is worse than none, because it has to be maintained.

```csharp
/// <summary>The artifact to run, by reference rather than by version string.</summary>
public EntityRef ArtifactRef { get; private set; } = null!;
```

Use `<remarks>` for the reasoning behind the shape, and `<para>` to separate distinct arguments.
Long `<remarks>` are acceptable on aggregates and workflows, where the decisions are genuinely
dense — see `GroupExecution` and `InstanceStepGroupPlanWorkflow`.

Do not write `<summary>Gets or sets the name.</summary>`.

---

## Section banners

Banner comments such as `// ── Intent ──` divide long files into the regions a reader navigates by.
They are structure, not explanation, and are exempt from the "why" rule. Use them in files with
genuinely distinct regions — aggregates, seeders, DI registration. Do not use them to divide a file
into two halves that should have been two files.

---

## An edit says which concurrency token it was made against

A command that edits something a caller has on screen implements `IExpectsConcurrencyToken` and takes
`long? ExpectedConcurrencyToken = null` as its last parameter; its handler needs nothing more. In the Portal, a sheet
sends the token of the aggregate it edits, through `Edited.ConcurrencyTokenOf`. The decision is in
[ADR008](./architecture-decisions/adr008-orchestrator-application-layer.md); code that depends on it cites it
there rather than restating it.

---

## An event says what happened

Every domain event implements `Describe()`: one sentence saying what happened to the entity, written from the facts
the event carries. It is what the event's audit entry reads as on the audit log and on every Audit tab, and it is
written into the entry when the entry is, never recomputed ([ADR003](./architecture-decisions/adr003-domain-modeling.md)).
A progress event (`IProgressEvent`) writes no entry and still describes itself, so it reads the same wherever it is
shown. The phrases live in `EventWording`, so the same change reads the same way on every type.

- **Past tense, and the entity is the subject left unsaid**: `Renamed from payments to payments-gateway`, not
  `Component renamed` or `Renames the component`. The page names the entity beside it.
- **No actor and no time.** The entry carries both, and the Portal puts them beside the sentence.
- **The entity's vocabulary**: a slot is torn down, a policy version is published, an artifact is quarantined. Closed-set values go through `EventWording.Term` (`InReview` reads `in review`), names drop their
  namespace unless the namespace is what changed, and counts up to nine are words (`one approval still owed`).
- **The reason, where there is one**, after a colon and in the words it was given in:
  `Archived: superseded by the shared gateway`. A tool's error goes through `EventWording.Excerpt`, first line only.
- **No ids.** A related thing the event names only by id is said without it — `Moved to another software system` —
  and where that leaves the sentence too thin, the event gains the fact rather than the sentence gaining the id.
- **No closing full stop**, and never more than 512 characters; `DomainEventDescriptionTests` checks both, and that
  no description is empty or only its event's name.

---

## TODOs

A `TODO` is acceptable for work that is genuinely small and genuinely next. A `TODO` that records a
**design decision not yet made** is a LEP or an ADR with `Status: proposed` — it will not be found
in a code comment when the decision is finally taken.
