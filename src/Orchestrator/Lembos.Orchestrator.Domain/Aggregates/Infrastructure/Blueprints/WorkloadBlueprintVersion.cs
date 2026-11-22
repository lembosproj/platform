namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A version of a workload's blueprint: a component's or a resource's, which is deployed into an environment (ADR005).
/// It names the environment blueprints it is designed against (ADR014).
/// </summary>
public abstract class WorkloadBlueprintVersion : BlueprintVersion
{
    // ── Content: frozen at publish ──

    private readonly List<Guid> _runsOn = [];

    /// <summary>
    /// The environment blueprints it is designed against. They say what it may read as <c>environment.outputs.*</c> and
    /// <c>environment.slot.dimensions.*</c>, and where it may be placed (ADR014). When empty, it reads neither and may
    /// be placed anywhere.
    /// </summary>
    /// <remarks>
    /// Blueprints rather than versions, so a landing zone's next release does not force every component to publish
    /// again. The check that decides is at placement, against the version an environment pins.
    /// </remarks>
    public IReadOnlyList<Guid> RunsOn => _runsOn.AsReadOnly();

    /// <summary>
    /// The <c>environment.outputs.*</c> names its inputs read: exactly what an environment must publish for it to
    /// resolve there.
    /// </summary>
    public IReadOnlyList<string> EnvironmentOutputNames() => EnvironmentOutputNames(level: null);

    /// <summary>The <c>environment.slot.dimensions.*</c> keys its inputs read.</summary>
    public IReadOnlyList<string> SlotDimensionNames() => SlotDimensionNames(level: null);

    /// <inheritdoc cref="BlueprintVersion.FindInput"/>
    public InputDefinition? FindInput(string name) => FindInput(level: null, name);

    // EF Core
    protected WorkloadBlueprintVersion() { }

    protected WorkloadBlueprintVersion(
        Guid blueprintId,
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdById)
        : base(blueprintId, versionTag, tool, description, createdById)
    {
    }

    // ── Content mutation (draft only) ──

    internal void SetRunsOn(IReadOnlyCollection<Guid> runsOn)
    {
        EnsureContentMutable();

        _runsOn.Clear();
        _runsOn.AddRange(runsOn.Where(id => id != Guid.Empty).Distinct().Order());

        ContentChanged();
    }

    // ── What only a workload's version holds ──

    private protected override void CopyContentOf(BlueprintVersion seed)
    {
        _runsOn.Clear();
        _runsOn.AddRange(((WorkloadBlueprintVersion)seed)._runsOn);
    }

    private protected override IEnumerable<string> HashedContent() =>
        _runsOn.Select(id => $"runs-on:{id}").Order(StringComparer.Ordinal);
}

/// <summary>A version of a component blueprint: what a component's spec pins.</summary>
public sealed class ComponentBlueprintVersion : WorkloadBlueprintVersion
{
    // EF Core
    private ComponentBlueprintVersion() { }

    /// <summary>An empty draft: a tag and its tool, filled in section by section.</summary>
    public ComponentBlueprintVersion(
        Guid blueprintId,
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdById)
        : base(blueprintId, versionTag, tool, description, createdById)
    {
    }
}

/// <summary>A version of a resource blueprint: what a resource's spec pins.</summary>
public sealed class ResourceBlueprintVersion : WorkloadBlueprintVersion
{
    // EF Core
    private ResourceBlueprintVersion() { }

    /// <summary>An empty draft: a tag and its tool, filled in section by section.</summary>
    public ResourceBlueprintVersion(
        Guid blueprintId,
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdById)
        : base(blueprintId, versionTag, tool, description, createdById)
    {
    }
}
