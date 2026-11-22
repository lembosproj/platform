using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A version of an environment blueprint: the landing zone it builds once per environment, what it builds at each slot
/// on top of it, the execution targets either level generates, the dimensions it requires of every slot, and what it
/// answers for names it stopped publishing (ADR005, ADR014).
/// </summary>
public sealed class EnvironmentBlueprintVersion : BlueprintVersion
{
    // ── Content: frozen at publish ──

    /// <summary>
    /// What each slot builds on top of the foundation, and how. Null where the foundation alone serves slots.
    /// </summary>
    public BlueprintTool? SlotTool { get; private set; }

    public bool HasSlotLevel => SlotTool is not null;

    public override EnvironmentLevel? OwnLevel => EnvironmentLevel.Foundation;

    public override IReadOnlyList<EnvironmentLevel?> Levels =>
        HasSlotLevel ? [EnvironmentLevel.Foundation, EnvironmentLevel.Slot] : [EnvironmentLevel.Foundation];

    /// <summary>
    /// The tool that builds <paramref name="level"/>: the version's own at the foundation, the slot tool at the slot
    /// level, and null at no level.
    /// </summary>
    public override BlueprintTool? ToolAt(EnvironmentLevel? level) => level switch
    {
        EnvironmentLevel.Foundation => Tool,
        EnvironmentLevel.Slot => SlotTool,
        _ => null
    };

    private readonly List<TargetGeneration> _generatesTargets = [];

    /// <summary>
    /// The execution targets that what this version builds generates, and how to reach them. At most one per type, each
    /// tied to the environment or the slot level. A deployment into a slot is resolved against them.
    /// </summary>
    public IReadOnlyList<TargetGeneration> GeneratesTargets => _generatesTargets.AsReadOnly();

    public bool Generates(ExecutionTargetType type) => _generatesTargets.Any(generation => generation.Type == type);

    private readonly List<OutputFallback> _outputFallbacks = [];

    /// <summary>
    /// What it answers for names it no longer publishes, so readers published before a rename keep resolving on this
    /// version.
    /// </summary>
    public IReadOnlyList<OutputFallback> OutputFallbacks => _outputFallbacks.AsReadOnly();

    private readonly List<DimensionDefinition> _dimensions = [];

    /// <summary>
    /// The slot dimensions that every slot of an environment built from it carries. It and everything that runs on it
    /// may read them as <c>environment.slot.dimensions.*</c>.
    /// </summary>
    public IReadOnlyList<DimensionDefinition> Dimensions => _dimensions.AsReadOnly();

    // EF Core
    private EnvironmentBlueprintVersion() { }

    /// <summary>An empty draft: a tag and its tool, filled in section by section.</summary>
    public EnvironmentBlueprintVersion(
        Guid blueprintId,
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdById)
        : base(blueprintId, versionTag, tool, description, createdById)
    {
    }

    /// <summary>
    /// Every name that an environment built from this version publishes to what runs on it, from both levels. A slot's
    /// realisation carries the foundation's outputs beside its own, and the slot's output wins a shared name.
    /// </summary>
    /// <remarks>Not the fallbacks: those keep old readers resolving, and nothing new is written against them.</remarks>
    public IReadOnlyList<OutputDefinition> PublishedOutputs =>
        [.. OutputsAt(EnvironmentLevel.Slot)
            .Concat(OutputsAt(EnvironmentLevel.Foundation))
            .DistinctBy(output => output.Name, StringComparer.Ordinal)
            .OrderBy(output => output.Name, StringComparer.Ordinal)];

    /// <summary>What this version answers for a name it publishes nowhere, or null.</summary>
    public OutputFallback? FallbackFor(string name) =>
        _outputFallbacks.FirstOrDefault(fallback => string.Equals(fallback.Name, name, StringComparison.Ordinal));

    // ── Content mutation (draft only) ──

    /// <summary>
    /// Sets the slot tool and the targets, with one generation per type. The blueprint checks which levels a generation
    /// may be tied to. Dropping the slot tool drops the slot level's inputs and outputs, which the tool holds.
    /// </summary>
    internal void UpdateComposition(BlueprintComposition? composition)
    {
        EnsureContentMutable();

        var generations = composition?.GeneratesTargets ?? [];
        var duplicate = generations.GroupBy(generation => generation.Type).FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
        {
            throw new OrchestratorDomainException(
                $"Two targets of type {duplicate.Key} are generated. One per type is what keeps deploying into a "
                + "slot a lookup rather than a choice.");
        }

        // The version's own tool exists from the moment a draft is started, its source arriving once a check
        // finds it; a slot tool exists only because a source was given for it.
        if (composition?.SlotTool is { Source: null })
            throw new OrchestratorDomainException("A slot level is built from an artifact of its own.");

        SlotTool = composition?.SlotTool;

        _generatesTargets.Clear();
        _generatesTargets.AddRange(generations);

        if (SlotTool is null)
            ForgetCandidateAt(EnvironmentLevel.Slot);

        ContentChanged();
    }

    /// <summary>Records or replaces the fallback for one name.</summary>
    internal void SetOutputFallback(OutputFallback fallback)
    {
        EnsureContentMutable();

        // A name has one source: a fallback beside an output of the same name — at either level, since readers see
        // both as one — would be a second answer nobody could tell was being read.
        if (Publishes(fallback.Name))
        {
            throw new OrchestratorDomainException(
                $"'{fallback.Name}' is still an output of this version, so it needs no fallback. A fallback answers "
                + "a name the version stopped publishing.");
        }

        if (fallback.ReadsOutput is { } reads && !Publishes(reads))
        {
            throw new OrchestratorDomainException(
                $"'{fallback.Name}' falls back to outputs.{reads}, which this version does not publish.");
        }

        _outputFallbacks.RemoveAll(existing => string.Equals(existing.Name, fallback.Name, StringComparison.Ordinal));
        _outputFallbacks.Add(fallback);

        ContentChanged();
    }

    internal void RemoveOutputFallback(string name)
    {
        EnsureContentMutable();

        if (_outputFallbacks.RemoveAll(existing => string.Equals(existing.Name, name?.Trim(), StringComparison.Ordinal)) == 0)
            throw new OrchestratorDomainException($"'{name?.Trim()}' has no fallback.");

        ContentChanged();
    }

    /// <summary>Requires a dimension of every slot, or rewords one already required.</summary>
    internal void SetDimension(DimensionDefinition dimension)
    {
        EnsureContentMutable();

        var index = _dimensions.FindIndex(existing => string.Equals(existing.Name, dimension.Name, StringComparison.Ordinal));

        if (index < 0)
            _dimensions.Add(dimension);
        else
            _dimensions[index] = dimension;

        ContentChanged();
    }

    internal void RemoveDimension(string name)
    {
        EnsureContentMutable();

        if (_dimensions.RemoveAll(existing => string.Equals(existing.Name, name?.Trim(), StringComparison.Ordinal)) == 0)
            throw new OrchestratorDomainException($"'{name?.Trim()}' is not a dimension this version requires.");

        ContentChanged();
    }

    // ── What only an environment blueprint's version holds ──

    private protected override void CopyContentOf(BlueprintVersion seed)
    {
        var environment = (EnvironmentBlueprintVersion)seed;

        SlotTool = environment.SlotTool;
        _generatesTargets.Clear();
        _generatesTargets.AddRange(environment._generatesTargets);

        // Carried forward, so a fallback is retired by a deliberate edit rather than by drafting the next version.
        _outputFallbacks.Clear();
        _outputFallbacks.AddRange(environment._outputFallbacks);

        _dimensions.Clear();
        _dimensions.AddRange(environment._dimensions);
    }

    /// <remarks>The slot level comes to exist here, when a source is first saved for it.</remarks>
    private protected override void SetTool(EnvironmentLevel? level, BlueprintTool tool)
    {
        switch (level)
        {
            case EnvironmentLevel.Foundation:
                Tool = tool;
                break;
            case EnvironmentLevel.Slot:
                SlotTool = tool;
                break;
            default:
                throw new OrchestratorDomainException(NoToolAt(level));
        }
    }

    private protected override string NoToolAt(EnvironmentLevel? level) =>
        level is null
            ? "An environment blueprint's version is built at two levels: say which, Foundation or Slot."
            : "This version builds nothing at each slot, so the slot level has no inputs or outputs. Give it a "
              + "slot-level source first.";

    private protected override void EnsureNoFallbackFor(string name)
    {
        if (FallbackFor(name?.Trim() ?? string.Empty) is not null)
        {
            throw new OrchestratorDomainException(
                $"'{name?.Trim()}' has a fallback. Remove it first: a name has one source.");
        }
    }

    private protected override IEnumerable<string> HashedContent() =>
    [
        SlotTool is null ? "slot:-" : $"slot:{SlotTool}",
        .. _generatesTargets.Select(generation => generation.ToString()).Order(StringComparer.Ordinal),
        .. _outputFallbacks.Select(fallback => fallback.ToString()).Order(StringComparer.Ordinal),
        .. _dimensions.Select(dimension => $"dimension:{dimension}").Order(StringComparer.Ordinal)
    ];
}

/// <summary>
/// What an environment blueprint version builds beyond its foundation: what it builds at each slot, and the execution
/// targets it generates.
/// </summary>
public sealed record BlueprintComposition(
    BlueprintTool? SlotTool,
    IReadOnlyList<TargetGeneration> GeneratesTargets)
{
    public static BlueprintComposition None { get; } = new(null, []);

    public bool IsEmpty => SlotTool is null && GeneratesTargets.Count == 0;
}
