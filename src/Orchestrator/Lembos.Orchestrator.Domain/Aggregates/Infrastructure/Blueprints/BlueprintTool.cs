using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// How a blueprint version is built and applied: the artifact, the tool's pinned build, what only that tool says of it
/// or reads off it, and the inputs it takes and the outputs it returns. One record per tool (ADR003).
/// </summary>
/// <remarks>
/// The record does not know which level it builds; the version says that. An apply never produces an execution
/// target: a cluster a blueprint builds is a realisation output of the environment instance that asked for it.
/// </remarks>
public abstract record BlueprintTool : PolymorphicValueObject<BlueprintToolType>
{
    protected BlueprintTool(
        BlueprintArtifactSource? source,
        string? version,
        IReadOnlyList<InputDefinition>? inputs,
        IReadOnlyList<OutputDefinition>? outputs)
    {
        Source = source;
        Version = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        Inputs = inputs ?? [];
        Outputs = outputs ?? [];

        if (Inputs.GroupBy(input => input.Name, StringComparer.Ordinal).FirstOrDefault(named => named.Count() > 1) is { } input)
            throw new OrchestratorDomainException($"'{input.Key}' is an input of this level twice.");

        if (Outputs.GroupBy(output => output.Name, StringComparer.Ordinal).FirstOrDefault(named => named.Count() > 1) is { } output)
            throw new OrchestratorDomainException($"'{output.Key}' is an output of this level twice.");
    }

    /// <summary>
    /// Where its artifact is fetched from. Null only on a draft that has not yet had a source saved, which publishing
    /// refuses.
    /// </summary>
    public BlueprintArtifactSource? Source { get; }

    /// <summary>
    /// The tool version pinned, such as <c>1.9.8</c> for Terraform, <c>1.13.9</c> for OpenTofu or <c>3.16.2</c> for
    /// Helm, fetched from its official distribution. Null where it is left to the platform's default for the tool.
    /// </summary>
    public string? Version { get; }

    public bool IsPinned => Version is not null;

    /// <summary>What the level takes, in the order an author reads them. An import keeps its module's order.</summary>
    public IReadOnlyList<InputDefinition> Inputs { get; }

    /// <summary>What the level returns, in the order an author reads them.</summary>
    public IReadOnlyList<OutputDefinition> Outputs { get; }

    public abstract BlueprintTool WithContract(IReadOnlyList<InputDefinition> inputs, IReadOnlyList<OutputDefinition> outputs);

    public BlueprintTool WithInputs(IReadOnlyList<InputDefinition> inputs) => WithContract(inputs, Outputs);

    public BlueprintTool WithOutputs(IReadOnlyList<OutputDefinition> outputs) => WithContract(Inputs, outputs);

    /// <summary>
    /// The key of the target the tool works against: the account a module keeps its state in or reaches first, or the
    /// cluster a chart installs into. Null for a module whose state the platform keeps and that reaches no target.
    /// </summary>
    public abstract TargetKey? RunsUnder { get; }

    /// <summary>
    /// Every key an environment must answer for it to run there: what it runs under, and each provider configuration
    /// its module was read to reach (ADR011).
    /// </summary>
    public virtual IReadOnlyList<TargetKey> Needs => RunsUnder is { } key ? [key] : [];

    /// <summary>
    /// What it needs <paramref name="key"/> for, worded to finish a refusal that starts "The slot level …".
    /// </summary>
    public abstract string Needing(TargetKey key);

    public static BlueprintTool For(ToolChoice choice, BlueprintArtifactSource? source = null) =>
        choice.Type switch
        {
            BlueprintToolType.Terraform => new TerraformTool(source, choice.Version, state: choice.State),
            BlueprintToolType.OpenTofu => new OpenTofuTool(source, choice.Version, state: choice.State),
            BlueprintToolType.Helm => new HelmTool(source, choice.Version),
            _ => throw new OrchestratorDomainException($"Invalid tool type '{choice.Type}'.")
        };

    /// <summary>
    /// The same artifact applied as <paramref name="choice"/> says, keeping its contract. Where it stays a module or
    /// stays a chart, it also keeps what was read off it and what its drift check leaves out. Pinning another build, or
    /// moving a module between Terraform and OpenTofu, changes neither: both read the same module the same way.
    /// </summary>
    public BlueprintTool AppliedAs(ToolChoice choice) =>
        (For(choice, Source), this) switch
        {
            (ModuleTool module, ModuleTool kept) =>
                module.With(Source, module.Version, kept.Providers, module.State, kept.DriftIgnores, Inputs, Outputs),
            (HelmTool helm, HelmTool kept) => new HelmTool(Source, helm.Version, kept.DriftIgnores, Inputs, Outputs),
            var (applied, _) => applied.WithContract(Inputs, Outputs)
        };

    /// <summary>
    /// The same artifact applied with <paramref name="declared"/> at the build the platform runs by default. It keeps
    /// where its state lives, because state moves only when an author asks for it.
    /// </summary>
    public BlueprintTool Unpinned(BlueprintToolType declared) =>
        AppliedAs(new ToolChoice(declared, State: declared.IsModuleTool() ? (this as ModuleTool)?.State : null));

    /// <summary>The same tool, built from <paramref name="source"/>.</summary>
    /// <remarks>
    /// What was read off the old module stays, and records what it was read from. The next check reads the new one, and
    /// a reading of another coordinate is not taken for this one (<see cref="ProviderReading.Describes"/>).
    /// </remarks>
    public abstract BlueprintTool From(BlueprintArtifactSource source);

    /// <summary>How it is applied, as a summary shows it: <c>Terraform 1.9.8, state in S3 under aws</c>.</summary>
    public string Applied => string.Join(", ", [Version is null ? Type.ToString() : $"{Type} {Version}", .. Said()]);

    /// <summary>
    /// Its artifact and how it is applied. It leaves out what was read off it, which the content hash does not hold,
    /// and its contract, which the version hashes row by row.
    /// </summary>
    public sealed override string ToString() => $"{Source?.ToString() ?? "-"}, {Applied}";

    /// <summary>What the author says of it beyond the tool and its build.</summary>
    protected virtual IEnumerable<string> Said() => [];

    /// <summary>
    /// By its rows' content, not its lists' identity: a tool read back from its column is the one written.
    /// </summary>
    public virtual bool Equals(BlueprintTool? other) =>
        base.Equals(other)
        && Equals(Source, other!.Source)
        && Version == other.Version
        && Inputs.SequenceEqual(other.Inputs)
        && Outputs.SequenceEqual(other.Outputs);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Source, Version, Inputs.Count, Outputs.Count);
}

/// <summary>
/// A module applied by a module tool: where it keeps its state, the providers it needs (ADR011), and which attributes
/// its drift check does not count. A record per tool below it says which binary applies it.
/// </summary>
public abstract record ModuleTool : BlueprintTool
{
    protected ModuleTool(
        BlueprintArtifactSource? source,
        string? version,
        ProviderReading? providers,
        TerraformState? state,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores,
        IReadOnlyList<InputDefinition>? inputs,
        IReadOnlyList<OutputDefinition>? outputs)
        : base(source, version, inputs, outputs)
    {
        Providers = providers;
        State = state ?? TerraformState.Platform;
        DriftIgnores = ResourceDriftIgnore.Checked(driftIgnores ?? []);
    }

    /// <summary>What a check last read its module to need of providers; null before any reading.</summary>
    public ProviderReading? Providers { get; }

    /// <summary>Where it keeps its state: with the platform, or in a backend under a key (ADR011).</summary>
    public TerraformState State { get; }

    /// <summary>
    /// The attributes a drift check does not count in the module's resources: those that something other than the
    /// module is meant to change (ADR005). Every attribute is counted where none is named.
    /// </summary>
    public IReadOnlyList<ResourceDriftIgnore> DriftIgnores { get; }

    /// <summary>
    /// The state's key where a target keeps it. Otherwise the module's first target: an unaliased provider before an
    /// aliased one, then in the order target types are listed. The tool step opens a session on its account.
    /// </summary>
    public override TargetKey? RunsUnder =>
        State.Key ?? Reached()
            .OrderBy(key => key.Alias is not null)
            .ThenBy(key => key.Type)
            .ThenBy(key => key.Alias, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <remarks>
    /// A module never read, or unreadable, adds nothing beyond its state. What it needs then shows at its first tool
    /// step.
    /// </remarks>
    public override IReadOnlyList<TargetKey> Needs =>
        [.. new[] { State.Key }.OfType<TargetKey>().Concat(Reached()).Distinct()];

    public override string Needing(TargetKey key) =>
        key == State.Key ? $"keeps its state under {key}" : $"calls a module that needs {key}";

    /// <summary>The same tool, as a check read its module to need.</summary>
    public ModuleTool WithProviders(ProviderReading reading) => With(Source, Version, reading, State, DriftIgnores, Inputs, Outputs);

    public override BlueprintTool From(BlueprintArtifactSource source) =>
        With(source, Version, Providers, State, DriftIgnores, Inputs, Outputs);

    public override BlueprintTool WithContract(IReadOnlyList<InputDefinition> inputs, IReadOnlyList<OutputDefinition> outputs) =>
        With(Source, Version, Providers, State, DriftIgnores, inputs, outputs);

    /// <summary>The same module, with its drift check leaving out <paramref name="ignores"/> instead.</summary>
    public ModuleTool IgnoringInDrift(IReadOnlyList<ResourceDriftIgnore> ignores) =>
        With(Source, Version, Providers, State, ignores, Inputs, Outputs);

    /// <summary>The same tool — the same binary — holding these parts.</summary>
    protected internal abstract ModuleTool With(
        BlueprintArtifactSource? source,
        string? version,
        ProviderReading? providers,
        TerraformState? state,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores,
        IReadOnlyList<InputDefinition>? inputs,
        IReadOnlyList<OutputDefinition>? outputs);

    protected override IEnumerable<string> Said() =>
    [
        .. State is PlatformState ? [] : new[] { State.ToString() },
        .. DriftIgnores.Count == 0 ? [] : new[] { $"drift leaves out {string.Join("; ", DriftIgnores)}" }
    ];

    public virtual bool Equals(ModuleTool? other) =>
        base.Equals(other) && Equals(Providers, other.Providers) && State == other.State
        && DriftIgnores.SequenceEqual(other.DriftIgnores);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Providers, State, DriftIgnores.Count);

    /// <summary>Every key the module was read to need a target for.</summary>
    private IEnumerable<TargetKey> Reached() =>
        Providers is ProvidersRead read
            ? read.Requirements.OfType<TargetedProviderRequirement>().Select(requirement => requirement.Key)
            : [];
}

public sealed record TerraformTool : ModuleTool
{
    /// <param name="state">Where it keeps its state; with the platform where null.</param>
    public TerraformTool(
        BlueprintArtifactSource? source = null,
        string? version = null,
        ProviderReading? providers = null,
        TerraformState? state = null,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores = null,
        IReadOnlyList<InputDefinition>? inputs = null,
        IReadOnlyList<OutputDefinition>? outputs = null)
        : base(source, version, providers, state, driftIgnores, inputs, outputs)
    {
    }

    public override BlueprintToolType Type => BlueprintToolType.Terraform;

    protected internal override ModuleTool With(
        BlueprintArtifactSource? source,
        string? version,
        ProviderReading? providers,
        TerraformState? state,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores,
        IReadOnlyList<InputDefinition>? inputs,
        IReadOnlyList<OutputDefinition>? outputs) =>
        new TerraformTool(source, version, providers, state, driftIgnores, inputs, outputs);
}

/// <summary>
/// A module applied with OpenTofu, the open-source fork of Terraform: the same module, state and providers, run by the
/// <c>tofu</c> binary.
/// </summary>
public sealed record OpenTofuTool : ModuleTool
{
    /// <param name="state">Where it keeps its state; with the platform where null.</param>
    public OpenTofuTool(
        BlueprintArtifactSource? source = null,
        string? version = null,
        ProviderReading? providers = null,
        TerraformState? state = null,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores = null,
        IReadOnlyList<InputDefinition>? inputs = null,
        IReadOnlyList<OutputDefinition>? outputs = null)
        : base(source, version, providers, state, driftIgnores, inputs, outputs)
    {
    }

    public override BlueprintToolType Type => BlueprintToolType.OpenTofu;

    protected internal override ModuleTool With(
        BlueprintArtifactSource? source,
        string? version,
        ProviderReading? providers,
        TerraformState? state,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores,
        IReadOnlyList<InputDefinition>? inputs,
        IReadOnlyList<OutputDefinition>? outputs) =>
        new OpenTofuTool(source, version, providers, state, driftIgnores, inputs, outputs);
}

/// <summary>
/// A chart applied with Helm. A chart reaches its cluster alone, so beyond its build it holds only the fields its drift
/// check leaves out.
/// </summary>
public sealed record HelmTool : BlueprintTool
{
    /// <param name="outputs">What is read off its chart's release; none where null.</param>
    public HelmTool(
        BlueprintArtifactSource? source = null,
        string? version = null,
        IReadOnlyList<ObjectDriftIgnore>? driftIgnores = null,
        IReadOnlyList<InputDefinition>? inputs = null,
        IReadOnlyList<OutputDefinition>? outputs = null)
        : base(source, version, inputs, outputs)
    {
        DriftIgnores = ObjectDriftIgnore.Checked(driftIgnores ?? []);
    }

    public override BlueprintToolType Type => BlueprintToolType.Helm;

    public override TargetKey RunsUnder => TargetKey.Cluster;

    /// <summary>
    /// The fields a drift check does not count in the chart's objects: those that something other than the release is
    /// meant to change (ADR005). Every field the chart sets is counted where none is named.
    /// </summary>
    public IReadOnlyList<ObjectDriftIgnore> DriftIgnores { get; }

    public override string Needing(TargetKey key) => $"installs its chart into {key}";

    public override BlueprintTool From(BlueprintArtifactSource source) => new HelmTool(source, Version, DriftIgnores, Inputs, Outputs);

    public override BlueprintTool WithContract(IReadOnlyList<InputDefinition> inputs, IReadOnlyList<OutputDefinition> outputs) =>
        new HelmTool(Source, Version, DriftIgnores, inputs, outputs);

    /// <summary>The same chart, with its drift check leaving out <paramref name="ignores"/> instead.</summary>
    public HelmTool IgnoringInDrift(IReadOnlyList<ObjectDriftIgnore> ignores) => new(Source, Version, ignores, Inputs, Outputs);

    protected override IEnumerable<string> Said() =>
        DriftIgnores.Count == 0 ? [] : [$"drift leaves out {string.Join("; ", DriftIgnores)}"];

    public bool Equals(HelmTool? other) =>
        base.Equals(other) && DriftIgnores.SequenceEqual(other.DriftIgnores);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), DriftIgnores.Count);
}

/// <summary>
/// How an author says an artifact is applied: the tool, the build pinned and, for a module, where it keeps its state.
/// An edit of the tool carries this, never what was read off the artifact.
/// </summary>
/// <param name="Version">The build pinned; the platform's default where null.</param>
/// <param name="State">Where a module keeps its state; with the platform where null. Refused for a chart.</param>
public sealed record ToolChoice(BlueprintToolType Type, string? Version = null, TerraformState? State = null)
{
    public BlueprintToolType Type { get; } = Enum.IsDefined(Type)
        ? Type
        : throw new OrchestratorDomainException($"Invalid tool type '{Type}'.");

    public TerraformState? State { get; } = !Type.IsModuleTool() && State is not null
        ? throw new OrchestratorDomainException(
            $"A chart keeps no state, so a Helm tool names nowhere for it, and '{State}' was given.")
        : State;
}
