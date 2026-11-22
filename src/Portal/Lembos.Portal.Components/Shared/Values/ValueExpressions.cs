using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Values;

/// <summary>
/// A value's expression as the Portal reads and sends it. On the way in, each case is read through its own fragment. On
/// the way out, each case becomes an input with only the one member that the case names.
/// </summary>
public static class ValueExpressions
{
    /// <summary>The JSON a value writes out, or null when the value is written another way.</summary>
    public static string? LiteralJson(this IInputValueFields? value) => (value?.Expression as ILiteralExpressionFields)?.Json;

    /// <summary>A stored value as an input, so saving carries it as it was read.</summary>
    public static InputValueInput ToInput(this IInputValueFields value) =>
        new() { Name = value.Name, Expression = value.Expression.ToInput() };

    public static ValueExpressionInput ToInput(this IValueExpressionFields expression) => expression switch
    {
        ILiteralExpressionFields literal => Literal(literal.Json),
        IReferenceExpressionFields { Reference: var reference } => new ValueExpressionInput { Reference = reference.ToInput() },
        ITemplateExpressionFields template => Template(template.Text),
        IDerivationExpressionFields derivation => new ValueExpressionInput { Derivation = derivation.Name },
        ISecretExpressionFields { Secret: var secret } => Secret(secret.VaultPath, secret.Key, secret.Version),
        _ => throw new InvalidOperationException($"No input says {expression.Written}.")
    };

    // An output of a level or a step's inputs is never a value an author supplies, so it has no member to go back under.
    public static ValueReferenceInput ToInput(this IValueReferenceFields reference) => reference switch
    {
        IDependencyReferenceFields dependency => Dependency(dependency.EntryType, dependency.EntryId, dependency.Output),
        IArtifactReferenceFields artifact => new ValueReferenceInput { Artifact = artifact.Name },
        IEnvironmentOutputReferenceFields output => new ValueReferenceInput { EnvironmentOutput = output.Name },
        IContextReferenceFields context => new ValueReferenceInput { Context = context.Name },
        _ => throw new InvalidOperationException($"No input reads {reference.Written}.")
    };

    public static InputValueInput Value(string name, ValueExpressionInput expression) =>
        new() { Name = name, Expression = expression };

    public static ValueExpressionInput Literal(string json) => new() { Literal = json };

    public static ValueExpressionInput Template(string text) => new() { Template = text };

    public static ValueExpressionInput Secret(string vaultPath, string key, string? version) => new()
    {
        Secret = new SecretReferenceInput
        {
            VaultPath = vaultPath,
            Key = key,
            Version = string.IsNullOrWhiteSpace(version) ? null : version
        }
    };

    public static ValueReferenceInput Dependency(string entryType, Guid entryId, string output) =>
        new() { Dependency = new DependencyReferenceInput { EntryType = entryType, EntryId = entryId, Output = output } };

    /// <summary>
    /// A reference as an author types it, sent under the member that its root names. Examples are <c>artifact.tag</c>,
    /// <c>environment.outputs.tier</c> and <c>component.name</c>, and for a chart's output <c>values.ingress.host</c>
    /// or <c>release.name</c>. The server checks the name, and refuses one sent under the wrong scope.
    /// </summary>
    public static ValueReferenceInput Read(string written) => written switch
    {
        _ when written.StartsWith(ArtifactRoot, StringComparison.Ordinal) => new ValueReferenceInput { Artifact = written[ArtifactRoot.Length..] },
        _ when written.StartsWith(EnvironmentOutputsRoot, StringComparison.Ordinal) =>
            new ValueReferenceInput { EnvironmentOutput = written[EnvironmentOutputsRoot.Length..] },
        _ when written.StartsWith(ValuesRoot, StringComparison.Ordinal) => new ValueReferenceInput { ResolvedInput = written[ValuesRoot.Length..] },
        _ => new ValueReferenceInput { Context = written }
    };

    private const string ArtifactRoot = "artifact.";

    private const string EnvironmentOutputsRoot = "environment.outputs.";

    // Read by a chart's output only: the values the chart was given.
    private const string ValuesRoot = "values.";
}
