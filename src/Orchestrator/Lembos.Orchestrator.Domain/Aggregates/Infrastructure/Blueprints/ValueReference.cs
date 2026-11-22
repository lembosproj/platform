using System.Diagnostics.CodeAnalysis;
using Lembos.Core;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A read from somewhere. One record per <see cref="ValueReferenceScope"/> (ADR003), each naming what it reads in its
/// own words: <c>artifact.digest</c>, <c>environment.stage</c>, <c>environment.outputs.dbTier</c>, or
/// <c>resource:{id}</c>'s <c>connection_string</c>.
/// </summary>
/// <remarks>
/// Stored as its parts where a question is asked of it, so "which spec versions read this entry" is an indexed lookup,
/// not a text search over every version. Elsewhere it is stored as written and read back through
/// <see cref="TryReadWritten"/>.
/// </remarks>
public abstract record ValueReference : PolymorphicValueObject<ValueReferenceScope>
{
    private protected ValueReference() { }

    /// <remarks>A literal may replace a varying default only when the schema closes its values (see ADR014).</remarks>
    public abstract bool VariesByEnvironment { get; }

    public static DependencyReference ToDependency(EntityRef entry, string output) => new(entry, output);

    private const string DependencyPrefix = "from:";

    /// <summary>
    /// Reads back what <see cref="object.ToString"/> wrote, including a dependency's <c>from:{type}:{id}:{output}</c>.
    /// False for anything else, and for a name the vocabulary no longer resolves.
    /// </summary>
    /// <remarks>
    /// For a value stored as written, never for an author's text. <see cref="ValueVocabulary.TryResolveReference"/>,
    /// which reads an author's text, refuses a dependency's form, because an author picks the entry and never types it.
    /// </remarks>
    public static bool TryReadWritten(string? written, [NotNullWhen(true)] out ValueReference? reference)
    {
        reference = null;

        if (written is null || !written.StartsWith(DependencyPrefix, StringComparison.Ordinal))
            return ValueVocabulary.TryResolveReference(written, out reference, out _);

        // The entry is "type:id", and the output key is everything after it.
        var rest = written[DependencyPrefix.Length..];
        var afterType = rest.IndexOf(':', StringComparison.Ordinal);
        var afterEntry = afterType < 0 ? -1 : rest.IndexOf(':', afterType + 1);

        if (afterEntry < 0 || afterEntry == rest.Length - 1 || !EntityRef.TryParse(rest[..afterEntry], out var entry))
            return false;

        reference = ToDependency(entry, rest[(afterEntry + 1)..]);
        return true;
    }

    /// <summary>
    /// The reference that a stored row's three columns make: its scope, the name it reads in that scope, and for a
    /// dependency the entry.
    /// </summary>
    public static ValueReference FromColumns(ValueReferenceScope scope, string name, EntityRef? entry) =>
        (scope, entry) switch
        {
            (ValueReferenceScope.Dependency, { } dependency) => new DependencyReference(dependency, name),
            (ValueReferenceScope.Dependency, null) => throw new OrchestratorDomainException(
                "A dependency reference must name the entry it reads from."),
            (_, not null) => throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(scope)} reference reads from the resolution context, so it cannot name an entry."),
            (ValueReferenceScope.Artifact, _) => new ArtifactReference(name),
            (ValueReferenceScope.Context, _) => new ContextReference(name),
            (ValueReferenceScope.EnvironmentOutputs, _) => new EnvironmentOutputReference(name),
            (ValueReferenceScope.Outputs, _) => new LevelOutputReference(name),
            (ValueReferenceScope.Values, _) => new ResolvedInputReference(name),
            _ => throw new OrchestratorDomainException($"Unknown reference scope '{scope}'.")
        };

    /// <summary>The columns a row stores it as: the inverse of <see cref="FromColumns"/>.</summary>
    public (ValueReferenceScope Scope, string Name, EntityRef? Entry) Columns => this switch
    {
        DependencyReference dependency => (Type, dependency.Output, dependency.Entry),
        ArtifactReference artifact => (Type, artifact.Name, null),
        ContextReference context => (Type, context.Name, null),
        EnvironmentOutputReference output => (Type, output.Name, null),
        LevelOutputReference output => (Type, output.Name, null),
        ResolvedInputReference input => (Type, input.Path, null),
        _ => throw new OrchestratorDomainException($"Unknown reference scope '{Type}'.")
    };

    private protected static string Required(string? name, string what) =>
        string.IsNullOrWhiteSpace(name)
            ? throw new OrchestratorDomainException($"A reference to {what} must name it.")
            : name.Trim();
}

/// <summary>
/// An output of a named catalogue entry: a resource or a component. A spec or environment version writes it, never a
/// blueprint (see ADR014).
/// </summary>
/// <remarks>It names the entry, never a placement, so each environment resolves it to its own copy.</remarks>
public sealed record DependencyReference : ValueReference
{
    public DependencyReference(EntityRef entry, string output)
    {
        Entry = entry ?? throw new OrchestratorDomainException("A dependency reference must name the entry it reads from.");
        Output = Required(output, "an entry's output");
    }

    /// <summary>The catalogue entry read: a <c>resource</c> or a <c>component</c>.</summary>
    public EntityRef Entry { get; }

    public string Output { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.Dependency;

    public override bool VariesByEnvironment => true;

    public override string ToString() => $"from:{Entry}:{Output}";
}

/// <summary>
/// A field of the artifact a release deploys: its repository, tag, digest or type, as in <c>artifact.digest</c>.
/// </summary>
/// <remarks>Never varies: a release deploys one digest everywhere, which gives promotion its meaning.</remarks>
public sealed record ArtifactReference : ValueReference
{
    public ArtifactReference(string name) => Name = Required(name, "an artifact field");

    public string Name { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.Artifact;

    public override bool VariesByEnvironment => false;

    public override string ToString() => $"{ValueVocabulary.ArtifactRoot}.{Name}";
}

/// <summary>
/// A name of the resolution context, written in full under its own root: <c>component.name</c>,
/// <c>environment.stage</c>, <c>environment.slot.dimensions.region</c>, <c>target.region</c>.
/// </summary>
/// <remarks>The root stays in the name, because without it <c>name</c> would be ambiguous.</remarks>
public sealed record ContextReference : ValueReference
{
    public ContextReference(string name) => Name = Required(name, "a context name");

    public string Name { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.Context;

    public override bool VariesByEnvironment =>
        Name.StartsWith("environment.", StringComparison.Ordinal) || Name.StartsWith("target.", StringComparison.Ordinal);

    public override string ToString() => Name;
}

/// <summary>An output the environment publishes to what runs on it: <c>environment.outputs.tier</c>.</summary>
public sealed record EnvironmentOutputReference : ValueReference
{
    public EnvironmentOutputReference(string name) => Name = Required(name, "an environment output");

    /// <summary>The output's name, without its <c>environment.outputs.</c> root.</summary>
    public string Name { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.EnvironmentOutputs;

    public override bool VariesByEnvironment => true;

    public override string ToString() => $"{ValueVocabulary.EnvironmentOutputsRoot}.{Name}";
}

/// <summary>
/// What the level that generates a target produced itself: <c>outputs.cluster_endpoint</c>. Only a target generation's
/// connection mapping reads it (ADR005).
/// </summary>
public sealed record LevelOutputReference : ValueReference
{
    public LevelOutputReference(string name) => Name = Required(name, "a level's output");

    /// <summary>The output's name, without its <c>outputs.</c> root.</summary>
    public string Name { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.Outputs;

    public override bool VariesByEnvironment => true;

    public override string ToString() => $"{ValueVocabulary.OutputsRoot}.{Name}";
}

/// <summary>
/// What a tool step was called with: the resolved inputs, by a dotted path, as in <c>values.ingress.host</c>. Only an
/// output mapping reads it, for a tool with no outputs of its own (ADR012).
/// </summary>
public sealed record ResolvedInputReference : ValueReference
{
    public ResolvedInputReference(string path) => Path = Required(path, "a resolved input");

    /// <summary>The dotted path into the inputs, without its <c>values.</c> root.</summary>
    public string Path { get; }

    public override ValueReferenceScope Type => ValueReferenceScope.Values;

    public override bool VariesByEnvironment => true;

    public override string ToString() => $"{ValueVocabulary.ValuesRoot}.{Path}";
}
