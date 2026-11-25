using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// One version of a Blueprint: where its artifact lives, how to run it, what inputs it takes and what it outputs. Each
/// blueprint type has a version type for what only its versions hold (<see cref="EnvironmentBlueprintVersion"/>,
/// <see cref="WorkloadBlueprintVersion"/>).
/// </summary>
public abstract class BlueprintVersion : VersionEntity
{
    public Guid BlueprintId => OwnerEntityId;

    // ── Content: frozen at publish ──

    /// <summary>
    /// What the version builds and how. For an environment blueprint, it builds the foundation. It is never null: a
    /// tool nobody pinned has its blueprint's declared tool type, written onto it when the draft was made.
    /// </summary>
    public BlueprintTool Tool { get; private protected set; } = null!;

    /// <summary>
    /// The tool that builds <paramref name="level"/>, or null. A workload's version has its one tool at no level. An
    /// environment blueprint's version has a tool at each level it builds.
    /// </summary>
    public virtual BlueprintTool? ToolAt(EnvironmentLevel? level) => level is null ? Tool : null;

    /// <summary>
    /// The level of <see cref="Tool"/>: null for a workload's version, the foundation for an environment's.
    /// </summary>
    public virtual EnvironmentLevel? OwnLevel => null;

    /// <summary>
    /// The levels it builds, each with its own tool. A workload's version has only null, for its one tool at no level.
    /// An environment's has the foundation, and the slot level when it builds something at each slot.
    /// </summary>
    public virtual IReadOnlyList<EnvironmentLevel?> Levels => [OwnLevel];

    /// <summary>The reference a module reads to take a snapshot before it is destroyed.</summary>
    public const string SnapshotBeforeDestroy = "retention.snapshotBeforeDestroy";

    /// <summary>
    /// Whether it can be told to take a snapshot before a destroy, because one of its inputs reads
    /// <see cref="SnapshotBeforeDestroy"/>. A retention that asks for a snapshot is refused against a version that
    /// cannot take one, at publish and when a teardown is asked for. Otherwise the destroy would run without one.
    /// </summary>
    public bool ReadsSnapshotBeforeDestroy =>
        Levels.SelectMany(InputsAt).Any(input => input.Value is { } value && ReadsSnapshot(value));

    private static bool ReadsSnapshot(DeclaredValue value) => Reads(value, SnapshotBeforeDestroy);

    /// <summary>The reference a module reads to tag what it makes with the instance's marks.</summary>
    public const string InstanceMarks = "instance.marks";

    /// <summary>
    /// Whether a level hands its module the instance's marks, because one of its inputs reads <see cref="InstanceMarks"/>.
    /// </summary>
    public bool ReadsInstanceMarksAt(EnvironmentLevel? level) =>
        InputsAt(level).Any(input => input.Value is { } value && Reads(value, InstanceMarks));

    private static bool Reads(DeclaredValue value, string name) => value switch
    {
        DeclaredValue.Leaf { Expression: ReferenceExpression reference } => reference.Reference.ToString() == name,
        DeclaredValue.Composite composite => composite.Members.Values.Any(member => Reads(member, name)),
        _ => false
    };

    /// <summary>
    /// What a level's module was last read to need of providers; null where it has not been read, or where the level is
    /// not applied with a module tool (ADR011).
    /// </summary>
    public ProviderReading? ProvidersAt(EnvironmentLevel? level) => (ToolAt(level) as ModuleTool)?.Providers;

    // ── A source on trial: content waiting on a check ──

    /// <summary>
    /// A coordinate an author proposed and the platform has not yet confirmed, held apart from
    /// <see cref="BlueprintTool.Source"/> so a draft never names an artifact nobody has found (ADR018).
    /// </summary>
    public BlueprintArtifactSource? CandidateSource { get; private set; }

    /// <summary>Which level the candidate would become the source of.</summary>
    public EnvironmentLevel? CandidateLevel { get; private set; }

    /// <summary>When the candidate's check was asked for and has not yet answered.</summary>
    public DateTimeOffset? CandidateRequestedAt { get; private set; }

    /// <summary>What the last check of the candidate found, kept while it stays a candidate.</summary>
    public BlueprintVersionAvailability? CandidateStatus { get; private set; }

    public string? CandidateMessage { get; private set; }

    public DateTimeOffset? CandidateCheckedAt { get; private set; }

    public bool IsCandidateCheckPending => CandidateRequestedAt is not null;

    // ── Observations: recorded about a published version, always writable ──

    public BlueprintVersionAvailability AvailabilityStatus { get; private set; }
    public DateTimeOffset? AvailabilityCheckedAt { get; private set; }
    public string? AvailabilityMessage { get; private set; }

    /// <summary>
    /// The digest the last check resolved. When it differs from the digest pinned on
    /// <see cref="BlueprintTool.Source"/>, the tag moved, which shows as
    /// <see cref="BlueprintVersionAvailability.DigestMismatch"/>.
    /// </summary>
    public string? ResolvedDigest { get; private set; }
    public DateTimeOffset? ResolvedDigestAt { get; private set; }

    /// <summary>
    /// What the last check found of the own level's artifact, apart from the slot level's. Null where it was never
    /// checked. <see cref="AvailabilityStatus"/> is the version's one answer, made from both levels.
    /// </summary>
    public BlueprintVersionAvailability? OwnArtifactAvailability { get; private set; }

    public string? OwnArtifactMessage { get; private set; }

    /// <summary>
    /// What the last check found of the slot level's artifact. Null where it was never checked, or there is no slot
    /// level.
    /// </summary>
    public BlueprintVersionAvailability? SlotArtifactAvailability { get; private set; }

    public string? SlotArtifactMessage { get; private set; }

    /// <summary>
    /// When a check of this version's artifact was last asked for and has not answered yet. Null when nothing is
    /// waiting. It is kept apart from <see cref="AvailabilityStatus"/>, because asking again does not make the last
    /// answer untrue (ADR018).
    /// </summary>
    public DateTimeOffset? CheckRequestedAt { get; private set; }

    /// <summary>
    /// The person whose change or request made the latest ask, so the check is made as theirs. Null where the platform
    /// asked.
    /// </summary>
    public Guid? CheckRequestedById { get; private set; }

    public bool IsCheckPending => CheckRequestedAt is not null;

    // EF Core
    protected BlueprintVersion() { }

    /// <summary>An empty draft: a tag and its tool, filled in section by section.</summary>
    protected BlueprintVersion(
        Guid blueprintId,
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdById)
        : base(blueprintId, versionTag, contentHash: null, description, createdById)
    {
        Tool = tool ?? throw new OrchestratorDomainException("A version is applied with a tool.");
        AvailabilityStatus = BlueprintVersionAvailability.Unknown;
        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// Whether the version is permitted (<see cref="VersionEntity.IsResolvable"/>) and a check found its artifact.
    /// </summary>
    public bool IsRunnable =>
        IsResolvable && AvailabilityStatus == BlueprintVersionAvailability.Available;

    public IReadOnlyList<InputDefinition> InputsAt(EnvironmentLevel? level) => ToolAt(level)?.Inputs ?? [];

    public IReadOnlyList<OutputDefinition> OutputsAt(EnvironmentLevel? level) => ToolAt(level)?.Outputs ?? [];

    public IEnumerable<(EnvironmentLevel? Level, InputDefinition Input)> EveryInput =>
        Levels.SelectMany(level => InputsAt(level).Select(input => (level, input)));

    public IEnumerable<(EnvironmentLevel? Level, OutputDefinition Output)> EveryOutput =>
        Levels.SelectMany(level => OutputsAt(level).Select(output => (level, output)));

    /// <summary>
    /// The input that a value's name addresses at a level. The name may point to a member below it: <c>ingress.host</c>
    /// finds <c>ingress</c>.
    /// </summary>
    public InputDefinition? FindInput(EnvironmentLevel? level, string name)
    {
        var root = ValuePath.Root(name);
        return InputsAt(level).FirstOrDefault(input => string.Equals(input.Name, root, StringComparison.Ordinal));
    }

    /// <summary>
    /// The <c>environment.outputs.*</c> names that a level's inputs read: exactly what an environment has to publish
    /// for this blueprint to resolve there.
    /// </summary>
    public IReadOnlyList<string> EnvironmentOutputNames(EnvironmentLevel? level) =>
        [.. InputsAt(level)
            .Select(input => input.Value)
            .OfType<DeclaredValue>()
            .SelectMany(value => value.References())
            .OfType<EnvironmentOutputReference>()
            .Select(reference => reference.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    /// <summary>The <c>environment.slot.dimensions.*</c> keys a level's inputs read.</summary>
    public IReadOnlyList<string> SlotDimensionNames(EnvironmentLevel? level) =>
        [.. InputsAt(level)
            .Select(input => input.Value)
            .OfType<DeclaredValue>()
            .SelectMany(value => value.References())
            .Select(ValueVocabulary.SlotDimensionKey)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    // ── Content mutation (draft only) ──
    //
    // Internal: each is routed through the blueprint, which knows its type and raises the event.

    /// <summary>Takes another version's content as this draft's starting point — never its tag.</summary>
    internal void CopyContentFrom(BlueprintVersion seed)
    {
        EnsureContentMutable();

        // Values, read from the seed's sources with what was read off them, and with the contract each level holds; a
        // source changed later is read again.
        Tool = seed.Tool;

        CopyContentOf(seed);
        SetContentHash(BuildContentHash());
    }

    internal void ReplaceSource(BlueprintArtifactSource source)
    {
        EnsureContentMutable();
        Tool = Tool.From(source ?? throw new OrchestratorDomainException("Artifact source is required."));
        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// Applies the version's own artifact with the tool <paramref name="choice"/> names, keeping what was read off it.
    /// A null choice unpins the tool: it goes back to <paramref name="declared"/> at the platform's default build.
    /// </summary>
    internal void ApplyWith(ToolChoice? choice, BlueprintToolType declared)
    {
        EnsureContentMutable();
        Tool = choice is null ? Tool.Unpinned(declared) : Tool.AppliedAs(choice);
        SetContentHash(BuildContentHash());
    }

    /// <summary>Replaces what a chart's drift check leaves out with <paramref name="ignores"/>.</summary>
    /// <exception cref="OrchestratorDomainException">Where the version is not applied with Helm.</exception>
    internal void IgnoreInDrift(IReadOnlyList<ObjectDriftIgnore> ignores)
    {
        EnsureContentMutable();

        if (Tool is not HelmTool helm)
        {
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' applies {Article.Before(Tool.Type)} module, so its drift rules name resources and their "
                + "attributes, not Kubernetes objects and their fields.");
        }

        Tool = helm.IgnoringInDrift(ignores);
        SetContentHash(BuildContentHash());
    }

    /// <summary>Replaces what a module's drift check leaves out with <paramref name="ignores"/>.</summary>
    /// <exception cref="OrchestratorDomainException">Where the version is not applied with a module tool.</exception>
    internal void IgnoreInDrift(IReadOnlyList<ResourceDriftIgnore> ignores)
    {
        EnsureContentMutable();

        if (Tool is not ModuleTool module)
        {
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' installs {Article.Before(Tool.Type)} chart, so its drift rules name Kubernetes objects and "
                + "their fields, not resources and their attributes.");
        }

        Tool = module.IgnoringInDrift(ignores);
        SetContentHash(BuildContentHash());
    }

    internal InputDefinition AddInput(EnvironmentLevel? level, InputDefinition input)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);
        EnsureInputNameFree(level, input.Name, except: null);

        var tool = ToolAt(level)!;
        SetTool(level, tool.WithInputs([.. tool.Inputs, input]));

        SetContentHash(BuildContentHash());
        return input;
    }

    /// <summary>
    /// Replaces the input called <paramref name="name"/> at its place in the list; a rename keeps the place.
    /// </summary>
    internal InputDefinition UpdateInput(EnvironmentLevel? level, string name, InputDefinition input)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);

        var at = IndexOfInput(level, name);
        EnsureInputNameFree(level, input.Name, except: name);

        var tool = ToolAt(level)!;
        SetTool(level, tool.WithInputs([.. tool.Inputs.Select((current, index) => index == at ? input : current)]));

        SetContentHash(BuildContentHash());
        return input;
    }

    internal void RemoveInputs(EnvironmentLevel? level, IReadOnlyCollection<string> names)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);

        // Every name is found first, so one that names nothing leaves the rest in place.
        var removed = names.Distinct(StringComparer.Ordinal).Select(name => IndexOfInput(level, name)).ToHashSet();

        var tool = ToolAt(level)!;
        SetTool(level, tool.WithInputs([.. tool.Inputs.Where((_, index) => !removed.Contains(index))]));

        SetContentHash(BuildContentHash());
    }

    internal OutputDefinition AddOutput(EnvironmentLevel? level, OutputDefinition output)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);
        EnsureOutputNameFree(level, output.Name, except: null);
        EnsureNoFallbackFor(output.Name);

        var tool = ToolAt(level)!;
        SetTool(level, tool.WithOutputs([.. tool.Outputs, output]));

        SetContentHash(BuildContentHash());
        return output;
    }

    /// <summary>
    /// Replaces the output called <paramref name="name"/> at its place in the list; a rename keeps the place.
    /// </summary>
    internal OutputDefinition UpdateOutput(EnvironmentLevel? level, string name, OutputDefinition output)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);

        var at = IndexOfOutput(level, name);
        EnsureOutputNameFree(level, output.Name, except: name);
        EnsureNoFallbackFor(output.Name);

        var tool = ToolAt(level)!;
        SetTool(level, tool.WithOutputs([.. tool.Outputs.Select((current, index) => index == at ? output : current)]));

        SetContentHash(BuildContentHash());
        return output;
    }

    internal void RemoveOutput(EnvironmentLevel? level, string name)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);

        var at = IndexOfOutput(level, name);
        var tool = ToolAt(level)!;
        SetTool(level, tool.WithOutputs([.. tool.Outputs.Where((_, index) => index != at)]));

        SetContentHash(BuildContentHash());
    }

    internal void RenameTo(string versionTag) => ChangeTag(versionTag);

    /// <summary>
    /// Records what a level's module was read to need. False when the reading equals what the version already holds,
    /// or when the level is not applied with a module tool, because a chart reaches its cluster alone.
    /// </summary>
    internal bool RecordProviders(EnvironmentLevel? level, ProviderReading reading)
    {
        EnsureContentMutable();
        EnsureLevelExists(level);

        if (ToolAt(level) is not ModuleTool module || Equals(module.Providers, reading))
            return false;

        SetTool(level, module.WithProviders(reading));
        return true;
    }

    // ── The candidate ──

    internal void Propose(EnvironmentLevel? level, BlueprintArtifactSource source)
    {
        EnsureContentMutable();

        if (level is { } named && !Enum.IsDefined(named))
            throw new OrchestratorDomainException($"Unknown level '{named}'.");

        CandidateSource = source ?? throw new OrchestratorDomainException("Artifact source is required.");
        CandidateLevel = level;
        CandidateRequestedAt = DateTimeOffset.UtcNow;
        CandidateStatus = null;
        CandidateMessage = null;
        CandidateCheckedAt = null;
    }

    /// <summary>
    /// Records what a check of the candidate found. True when it found the artifact and the candidate became
    /// the level's source.
    /// </summary>
    /// <remarks>An answer about a coordinate that is no longer the candidate is dropped (ADR018).</remarks>
    /// <param name="declared">The blueprint's declared tool type, for a slot level that this source creates.</param>
    internal bool RecordCandidateCheck(
        BlueprintToolType declared,
        BlueprintArtifactSource checkedSource,
        BlueprintVersionAvailability status,
        string? message,
        string? resolvedDigest,
        DateTimeOffset checkedAt)
    {
        // A version published meanwhile is frozen, and its candidate can no longer become anything.
        if (Status != VersionStatus.Draft || CandidateSource is null || !Equals(CandidateSource, checkedSource))
            return false;

        if (status != BlueprintVersionAvailability.Available)
        {
            CandidateStatus = status;
            CandidateMessage = message;
            CandidateCheckedAt = checkedAt;
            CandidateRequestedAt = null;
            return false;
        }

        if (string.IsNullOrWhiteSpace(resolvedDigest))
        {
            throw new OrchestratorDomainException(
                "Reporting a candidate as Available requires the digest that was resolved.");
        }

        var level = CandidateLevel;
        Promote(level, CandidateSource, declared);

        // The version's own artifact is the one the recorded digest describes, and its level's answer is the version's,
        // not an earlier check's. With a slot level beside it, the other level's answer is not known to still hold, so
        // the whole version is checked again.
        if (level != EnvironmentLevel.Slot && ToolAt(EnvironmentLevel.Slot) is null)
        {
            RecordAvailability(BlueprintVersionAvailability.Available, null, resolvedDigest, checkedAt,
                own: new ArtifactFound(BlueprintVersionAvailability.Available, null));
        }
        else
        {
            ForgetAvailability();
        }

        return true;
    }

    /// <summary>Makes a coordinate the level's source without waiting on a check. Publishing still waits.</summary>
    internal void SaveSourceUnchecked(EnvironmentLevel? level, BlueprintArtifactSource source, BlueprintToolType declared)
    {
        EnsureContentMutable();
        Promote(level, source ?? throw new OrchestratorDomainException("Artifact source is required."), declared);
        ForgetAvailability();
    }

    private void Promote(EnvironmentLevel? level, BlueprintArtifactSource source, BlueprintToolType declared)
    {
        EnsureContentMutable();

        SetTool(level, ToolAt(level)?.From(source) ?? BlueprintTool.For(new ToolChoice(declared), source));

        ClearCandidate();
        SetContentHash(BuildContentHash());
    }

    private protected void ClearCandidate()
    {
        CandidateSource = null;
        CandidateLevel = null;
        CandidateRequestedAt = null;
        CandidateStatus = null;
        CandidateMessage = null;
        CandidateCheckedAt = null;
    }

    // ── Observation ──

    /// <summary>
    /// Records what a check of this version's artifacts found. An environment blueprint with a slot level has two
    /// artifacts, and the version is runnable only if every level can be fetched. Not guarded by
    /// <see cref="VersionEntity.EnsureContentMutable"/>, because published versions are the ones worth checking.
    /// </summary>
    /// <param name="own">What the own level's fetch found, where the check reported it apart.</param>
    /// <param name="slot">What the slot level's fetch found, where the version has a slot level.</param>
    public void RecordAvailability(
        BlueprintVersionAvailability status,
        string? message,
        string? resolvedDigest,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo = null,
        ArtifactFound? own = null,
        ArtifactFound? slot = null)
    {
        if (!Enum.IsDefined(status))
            throw new OrchestratorDomainException($"Invalid availability status '{status}'.");
        if (own is { } ownFound && !Enum.IsDefined(ownFound.Availability)
            || slot is { } slotFound && !Enum.IsDefined(slotFound.Availability))
        {
            throw new OrchestratorDomainException("Invalid availability status for a level's artifact.");
        }
        if (status == BlueprintVersionAvailability.Available && string.IsNullOrWhiteSpace(resolvedDigest))
            throw new OrchestratorDomainException(
                "Reporting a version as Available requires the digest that was resolved — " +
                "without it there is nothing to detect a moved tag against.");

        AvailabilityStatus = status;
        AvailabilityMessage = message;
        AvailabilityCheckedAt = checkedAt;
        CheckRequestedAt = CheckAsks.Answered(CheckRequestedAt, askedUpTo);

        if (own is not null)
            (OwnArtifactAvailability, OwnArtifactMessage) = (own.Availability, own.Message);
        if (slot is not null)
            (SlotArtifactAvailability, SlotArtifactMessage) = (slot.Availability, slot.Message);

        if (!string.IsNullOrWhiteSpace(resolvedDigest))
        {
            ResolvedDigest = resolvedDigest;
            ResolvedDigestAt = checkedAt;
        }
    }

    internal void AskForCheck(Guid? askedById)
    {
        CheckRequestedAt = DateTimeOffset.UtcNow;
        CheckRequestedById = askedById;
    }

    /// <summary>
    /// Closes the asks that a check made at <paramref name="upTo"/> was for, about the version's artifacts and about a
    /// proposed source, once that check ended, answered or not. An ask made later stays open, and the next check is
    /// made from it.
    /// </summary>
    /// <remarks>
    /// A proposed source whose check ended without an answer stays proposed, with no answer, until it is proposed
    /// again.
    /// </remarks>
    /// <returns>Whether an ask was open and was closed.</returns>
    internal bool CloseCheckRequests(DateTimeOffset upTo)
    {
        var closed = CheckAsks.Close(CheckRequestedAt, upTo, open => CheckRequestedAt = open);
        return CheckAsks.Close(CandidateRequestedAt, upTo, open => CandidateRequestedAt = open) || closed;
    }

    /// <summary>Drops what was observed about an artifact this draft no longer names.</summary>
    /// <remarks>
    /// A stale Available is worse than Unknown. The publish gate reads it, so a draft re-pointed at a repository nobody
    /// has tried could be published because of the check of the one before.
    /// </remarks>
    internal void ForgetAvailability()
    {
        AvailabilityStatus = BlueprintVersionAvailability.Unknown;
        AvailabilityMessage = null;
        AvailabilityCheckedAt = null;
        ResolvedDigest = null;
        ResolvedDigestAt = null;
        (OwnArtifactAvailability, OwnArtifactMessage) = (null, null);
        (SlotArtifactAvailability, SlotArtifactMessage) = (null, null);
    }

    public bool HasDigestMismatch =>
        Tool.Source?.Digest is { } pinned
        && ResolvedDigest is not null
        && !string.Equals(pinned, ResolvedDigest, StringComparison.OrdinalIgnoreCase);

    // ── Rules ──

    // ── What each type of version adds ──

    private protected abstract void CopyContentOf(BlueprintVersion seed);

    /// <summary>What only this type of version holds, as the content hash reads it.</summary>
    private protected abstract IEnumerable<string> HashedContent();

    private protected virtual void SetTool(EnvironmentLevel? level, BlueprintTool tool)
    {
        if (level is not null)
            throw new OrchestratorDomainException(NoToolAt(level));

        Tool = tool;
    }

    /// <summary>Why <paramref name="level"/> names nothing this version builds.</summary>
    private protected virtual string NoToolAt(EnvironmentLevel? level) =>
        "A component's or resource's blueprint version is built as one where it is placed: what it holds is at no level. "
        + "Only an environment blueprint's version has a foundation and slots.";

    /// <summary>
    /// Refuses an output whose name the version answers with a fallback. Only an environment blueprint has fallbacks.
    /// </summary>
    private protected virtual void EnsureNoFallbackFor(string name)
    {
    }

    /// <summary>
    /// Drops a candidate proposed for a level the version no longer builds. Its inputs and outputs went with its tool.
    /// </summary>
    private protected void ForgetCandidateAt(EnvironmentLevel level)
    {
        if (CandidateLevel == level)
            ClearCandidate();
    }

    private protected void ContentChanged() => SetContentHash(BuildContentHash());

    // ── Rules ──

    private protected void EnsureLevelExists(EnvironmentLevel? level)
    {
        if (ToolAt(level) is null)
            throw new OrchestratorDomainException(NoToolAt(level));
    }

    private void EnsureInputNameFree(EnvironmentLevel? level, string name, string? except)
    {
        if (!string.Equals(name, except, StringComparison.Ordinal)
            && InputsAt(level).Any(input => string.Equals(input.Name, name, StringComparison.Ordinal)))
        {
            throw new OrchestratorDomainException($"'{name}' is already an input of this level.");
        }
    }

    private void EnsureOutputNameFree(EnvironmentLevel? level, string name, string? except)
    {
        if (!string.Equals(name, except, StringComparison.Ordinal)
            && OutputsAt(level).Any(output => string.Equals(output.Name, name, StringComparison.Ordinal)))
        {
            throw new OrchestratorDomainException($"'{name}' is already an output of this level.");
        }
    }

    /// <summary>Whether either level publishes <paramref name="name"/> — what readers of the environment see.</summary>
    internal bool Publishes(string name) =>
        Levels.Any(level => OutputsAt(level).Any(output => string.Equals(output.Name, name, StringComparison.Ordinal)));

    private int IndexOfInput(EnvironmentLevel? level, string name) =>
        IndexOf(InputsAt(level).Select(input => input.Name), name)
        ?? throw new OrchestratorDomainException($"'{name?.Trim()}' is not an input of {Describe(level)} of version '{VersionTag}'.");

    private int IndexOfOutput(EnvironmentLevel? level, string name) =>
        IndexOf(OutputsAt(level).Select(output => output.Name), name)
        ?? throw new OrchestratorDomainException($"'{name?.Trim()}' is not an output of {Describe(level)} of version '{VersionTag}'.");

    private static int? IndexOf(IEnumerable<string> names, string? name)
    {
        var index = 0;

        foreach (var candidate in names)
        {
            if (string.Equals(candidate, name?.Trim(), StringComparison.Ordinal))
                return index;

            index++;
        }

        return null;
    }

    private static string Describe(EnvironmentLevel? level) => level switch
    {
        EnvironmentLevel.Foundation => "the foundation",
        EnvironmentLevel.Slot => "the slot level",
        _ => "this level"
    };

    private string BuildContentHash()
    {
        var payload = string.Join('|',
            [
                Tool.ToString(),
                .. HashedContent(),
                .. Levels.SelectMany(level => InputsAt(level).Select((input, index) => $"{level}:input:{index}:{input}"))
                    .Order(StringComparer.Ordinal),
                .. Levels.SelectMany(level => OutputsAt(level).Select((output, index) => $"{level}:output:{index}:{output}"))
                    .Order(StringComparer.Ordinal)
            ]);

        return $"sha256:{Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))}";
    }
}
