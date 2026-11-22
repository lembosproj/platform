using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>How the platform answers a provider configuration a module needs.</summary>
public enum ProviderRequirementType
{
    Targeted,

    Credentialless,

    ModuleConfigured,

    Unsupported
}

/// <summary>
/// A provider configuration a level's module needs from the tool step's root module: a provider by its local name, and
/// by alias where the module takes several of one, as in <c>aws</c>, <c>aws.dns</c> (ADR011). One record per way the
/// platform answers it, so only the targeted one names a target type and key.
/// </summary>
/// <remarks>
/// Read from the module, never declared. The closed table in <see cref="TerraformProviderSources"/> decides the case
/// (<see cref="For"/>) on every load, and the case is not stored (see ADR011).
/// </remarks>
public abstract record ProviderRequirement : PolymorphicValueObject<ProviderRequirementType>
{
    protected ProviderRequirement(string localName, string source, string? alias)
    {
        LocalName = TerraformNames.Checked(localName, "A provider's local name");
        Source = string.IsNullOrWhiteSpace(source)
            ? throw new OrchestratorDomainException($"Provider '{LocalName}' names no source.")
            : TerraformProviderSources.Normalize(source);
        Alias = string.IsNullOrWhiteSpace(alias) ? null : TerraformNames.Checked(alias, $"An alias of provider '{LocalName}'");
    }

    public string LocalName { get; }

    /// <summary>The registry source, as one name across registries: <c>hashicorp/aws</c>.</summary>
    public string Source { get; }

    public string? Alias { get; }

    /// <summary>The case that the platform's table makes of what a module says it needs of one provider.</summary>
    /// <param name="configuredByModule">Whether the module configures it in a <c>provider</c> block of its own.</param>
    public static ProviderRequirement For(string localName, string source, string? alias = null, bool configuredByModule = false)
    {
        if (configuredByModule)
            return new ModuleConfiguredProviderRequirement(localName, source, alias);

        if (string.IsNullOrWhiteSpace(source))
            throw new OrchestratorDomainException($"Provider '{localName}' names no source.");

        if (TerraformProviderSources.TakesNoCredential(source))
            return new CredentiallessProviderRequirement(localName, source, alias);

        return TerraformProviderSources.TargetTypeOf(source) is null
            ? new UnsupportedProviderRequirement(localName, source, alias)
            : new TargetedProviderRequirement(localName, source, alias);
    }

    /// <summary>As a module's <c>providers</c> map writes it: <c>aws.dns</c>.</summary>
    public sealed override string ToString() => Alias is null ? LocalName : $"{LocalName}.{Alias}";
}

/// <summary>A provider configured from the target an environment names under its key.</summary>
public sealed record TargetedProviderRequirement : ProviderRequirement
{
    public TargetedProviderRequirement(string localName, string source, string? alias = null)
        : base(localName, source, alias)
    {
        if (TerraformProviderSources.TargetTypeOf(Source) is null)
            throw new OrchestratorDomainException($"'{this}' is {Source}, which no target configures.");
    }

    public override ProviderRequirementType Type => ProviderRequirementType.Targeted;

    public ExecutionTargetType TargetType => TerraformProviderSources.TargetTypeOf(Source)!.Value;

    /// <summary>
    /// The key a target answers it under in an environment: <c>aws.dns</c>, or <c>azure</c> for <c>azurerm</c>.
    /// </summary>
    public TargetKey Key => new(TargetType, Alias);
}

/// <summary>A provider that needs no target, because it reaches nothing outside the tool step: <c>random</c>.</summary>
public sealed record CredentiallessProviderRequirement : ProviderRequirement
{
    public CredentiallessProviderRequirement(string localName, string source, string? alias = null)
        : base(localName, source, alias)
    {
        if (!TerraformProviderSources.TakesNoCredential(Source))
            throw new OrchestratorDomainException($"'{this}' is {Source}, which needs a credential.");
    }

    public override ProviderRequirementType Type => ProviderRequirementType.Credentialless;
}

/// <summary>A provider the module configures in a <c>provider</c> block of its own, so it is handed nothing.</summary>
public sealed record ModuleConfiguredProviderRequirement : ProviderRequirement
{
    public ModuleConfiguredProviderRequirement(string localName, string source, string? alias = null)
        : base(localName, source, alias)
    {
    }

    public override ProviderRequirementType Type => ProviderRequirementType.ModuleConfigured;
}

/// <summary>
/// A provider that needs a credential that no target the platform reaches can give. A version whose module needs one is
/// not published, and work that uses one is refused.
/// </summary>
public sealed record UnsupportedProviderRequirement : ProviderRequirement
{
    public UnsupportedProviderRequirement(string localName, string source, string? alias = null)
        : base(localName, source, alias)
    {
        if (TerraformProviderSources.TakesNoCredential(Source) || TerraformProviderSources.TargetTypeOf(Source) is not null)
            throw new OrchestratorDomainException($"'{this}' is {Source}, which the platform configures.");
    }

    public override ProviderRequirementType Type => ProviderRequirementType.Unsupported;
}

/// <summary>Whether a level's module could be read for what it needs of providers.</summary>
public enum ProviderReadingType
{
    Read,
    Unreadable
}

/// <summary>
/// What a level's module was read to need, and the source and digest it was read at, or why it could not be read. The
/// <see cref="ModuleTool"/> it was read from holds it.
/// </summary>
/// <remarks>
/// Kept with what it was read from, because a draft's source changes. A reading of the module that the level named
/// before is not what the level needs now, and the next check reads it again (ADR018).
/// </remarks>
public abstract record ProviderReading : PolymorphicValueObject<ProviderReadingType>
{
    protected ProviderReading(string readFrom, string digest)
    {
        ReadFrom = string.IsNullOrWhiteSpace(readFrom)
            ? throw new OrchestratorDomainException("A reading names the coordinate it was made of.")
            : readFrom;
        Digest = digest ?? throw new ArgumentNullException(nameof(digest));
    }

    /// <summary>The coordinate read, as the level's source writes it.</summary>
    public string ReadFrom { get; }

    public string Digest { get; }

    /// <summary>Whether it was read from the module <paramref name="source"/> names now.</summary>
    public bool Describes(BlueprintArtifactSource? source) =>
        source is not null
        && string.Equals(ReadFrom, source.ToString(), StringComparison.Ordinal)
        && (source.Digest is null || string.Equals(source.Digest, Digest, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A module read: every provider configuration it needs.</summary>
public sealed record ProvidersRead : ProviderReading
{
    public ProvidersRead(string readFrom, string digest, IReadOnlyList<ProviderRequirement> requirements)
        : base(readFrom, digest)
    {
        ArgumentNullException.ThrowIfNull(requirements);

        Requirements = requirements;
    }

    public override ProviderReadingType Type => ProviderReadingType.Read;

    public IReadOnlyList<ProviderRequirement> Requirements { get; }

    /// <summary>
    /// The same reading, requirement for requirement. A record's own equality compares the list by reference, so two
    /// equal readings built apart would differ.
    /// </summary>
    public bool Equals(ProvidersRead? other) =>
        other is not null
        && ReadFrom == other.ReadFrom
        && string.Equals(Digest, other.Digest, StringComparison.OrdinalIgnoreCase)
        && Requirements.SequenceEqual(other.Requirements);

    public override int GetHashCode() =>
        Requirements.Aggregate(HashCode.Combine(ReadFrom, Digest.ToLowerInvariant()), HashCode.Combine);
}

/// <summary>A module that could not be read, and why, in place of what it needs.</summary>
public sealed record ProvidersUnreadable : ProviderReading
{
    public ProvidersUnreadable(string readFrom, string digest, string reason)
        : base(readFrom, digest)
    {
        Reason = string.IsNullOrWhiteSpace(reason)
            ? throw new OrchestratorDomainException("An unreadable module's reading says why.")
            : reason.Trim();
    }

    public override ProviderReadingType Type => ProviderReadingType.Unreadable;

    public string Reason { get; }
}
