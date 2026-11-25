using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A target an environment blueprint builds, and how to reach it: its type, how it is authenticated, and where each
/// connection field is read from.
/// </summary>
/// <remarks>
/// The module author says which output is the endpoint and which the namespace, so nothing is guessed from output
/// names. Each field is one reference in the shared vocabulary, never an expression. Only an environment blueprint
/// generates a target (ADR011).
/// </remarks>
public sealed class TargetGeneration : ValueObject
{
    public EnvironmentLevel Level { get; }

    public ExecutionTargetType Type { get; }

    public CredentialMethod Method { get; }

    /// <summary>Each connection field the type and method require, and where it is read from.</summary>
    public IReadOnlyDictionary<string, ValueReference> Connection { get; }

    public TargetGeneration(
        EnvironmentLevel level,
        ExecutionTargetType type,
        CredentialMethod method,
        IReadOnlyDictionary<string, ValueReference> connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (!Enum.IsDefined(level))
            throw new OrchestratorDomainException($"Unknown target generation level '{level}'.");

        if (!ExecutionTargetTypeRules.Of(type).Allows(method))
            throw new OrchestratorDomainException($"'{method}' is not a way to authenticate to {Article.Before(type)}.");

        var methodRules = CredentialMethodRules.Of(method);

        // A generated target stores nothing; its credential is its parent's, exchanged. A method that holds
        // material has nowhere to get it from here.
        if (!methodRules.IsExchange)
        {
            throw new OrchestratorDomainException(
                $"A generated {type} must be reached by exchanging its parent's credential, and '{method}' "
                + "holds one of its own.");
        }

        var required = methodRules.GeneratedFields;
        var missing = required.Where(field => !connection.ContainsKey(field)).ToList();
        var extra = connection.Keys.Where(field => !required.Contains(field, StringComparer.Ordinal)).ToList();

        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(type)} reached by {method} maps exactly {string.Join(", ", required)}."
                + (missing.Count > 0 ? $" Missing: {string.Join(", ", missing)}." : string.Empty)
                + (extra.Count > 0 ? $" Not a field of it: {string.Join(", ", extra)}." : string.Empty));
        }

        foreach (var (field, reference) in connection)
            EnsureReadable(level, field, reference);

        Level = level;
        Type = type;
        Method = method;
        Connection = new SortedDictionary<string, ValueReference>(
            connection.ToDictionary(entry => entry.Key, entry => entry.Value), StringComparer.Ordinal);
    }

    /// <summary>The <c>environment.outputs.*</c> names the mapping reads.</summary>
    public IEnumerable<string> EnvironmentOutputNames =>
        Connection.Values.OfType<EnvironmentOutputReference>().Select(reference => reference.Name);

    /// <summary>The <c>environment.slot.dimensions.*</c> keys the mapping reads.</summary>
    public IEnumerable<string> SlotDimensionNames =>
        Connection.Values.Select(ValueVocabulary.SlotDimensionKey).OfType<string>();

    /// <summary>The <c>outputs.*</c> names the mapping reads: the generating level's own.</summary>
    public IEnumerable<string> OwnOutputNames =>
        Connection.Values.OfType<LevelOutputReference>().Select(reference => reference.Name);

    /// <summary>
    /// The connection fields, read from what the levels produced. Fields that cannot be read are returned by name, not
    /// guessed. A rollout would fail against a half-described target, so the materialiser skips it and says why.
    /// </summary>
    public (IReadOnlyDictionary<string, string> Fields, IReadOnlyList<string> Unresolved) Resolve(
        TargetGenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var unresolved = new List<string>();

        foreach (var (field, reference) in Connection)
        {
            if (Read(reference, context) is { Length: > 0 } value)
                fields[field] = value;
            else
                unresolved.Add($"{field} ← {reference}");
        }

        return (fields, unresolved);
    }

    /// <summary>
    /// The connection that a target generated here is given, built from what the levels produced: the fields it maps,
    /// and its parent's emulator, which the exchange runs against. Null when a field cannot be read. Those fields are
    /// returned by name, as <see cref="Resolve"/> returns them.
    /// </summary>
    public (ExecutionTargetConnection? Connection, IReadOnlyList<string> Unresolved) Connect(
        TargetGenerationContext context,
        ExecutionTargetConnection parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var (fields, unresolved) = Resolve(context);

        if (unresolved.Count > 0)
            return (null, unresolved);

        var connection = ExecutionTargetConnection.For(
            Type,
            emulatorUrl: parent.EmulatorUrl,
            serverUrl: fields.GetValueOrDefault(ConnectionFields.ServerUrl),
            certificateAuthority: fields.GetValueOrDefault(ConnectionFields.CertificateAuthority),
            usePathStyle: parent is AwsAccountConnection { UsePathStyle: true },
            clusterName: fields.GetValueOrDefault(ConnectionFields.ClusterName),
            region: fields.GetValueOrDefault(ConnectionFields.Region),
            @namespace: fields.GetValueOrDefault(ConnectionFields.Namespace),
            resourceGroup: fields.GetValueOrDefault(ConnectionFields.ResourceGroup));

        return (connection, []);
    }

    private static string? Read(ValueReference reference, TargetGenerationContext context) => reference switch
    {
        EnvironmentOutputReference output => Text(context.EnvironmentOutputs.GetValueOrDefault(output.Name)),
        LevelOutputReference output => Text(context.Outputs.GetValueOrDefault(output.Name)),
        ContextReference named => named.Name switch
        {
            "environment.name" => context.EnvironmentName,
            "environment.namespace" => context.EnvironmentNamespace,
            "environment.qualifiedName" => context.EnvironmentQualifiedName,
            "environment.stage" => context.EnvironmentStage,
            "environment.slot.name" => context.SlotName,
            _ when ValueVocabulary.SlotDimensionKey(reference) is { } key =>
                context.SlotDimensions.GetValueOrDefault(key),
            _ => null
        },
        _ => null
    };

    /// <summary>
    /// An output's value as text. Outputs are recorded as JSON, and a connection field is a string. So a JSON string is
    /// unquoted, and any other JSON value gives null rather than being turned into text for an endpoint.
    /// </summary>
    private static string? Text(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);

            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.String
                ? document.RootElement.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // Written unencoded by something that should have encoded it. A bare word is what it meant.
            return json.Trim();
        }
    }

    private static void EnsureReadable(EnvironmentLevel level, string field, ValueReference reference)
    {
        var readable = reference switch
        {
            EnvironmentOutputReference or LevelOutputReference => true,
            ContextReference { Name: var name } when name.StartsWith("environment.slot.", StringComparison.Ordinal) =>
                level == EnvironmentLevel.Slot,
            ContextReference { Name: var name } when name.StartsWith("environment.", StringComparison.Ordinal) => true,
            _ => false
        };

        if (!readable)
        {
            throw new OrchestratorDomainException(
                level == EnvironmentLevel.Foundation
                    ? $"'{field}' reads {reference}, and a foundation target is shared by every slot, so it "
                      + "may read only outputs.*, environment.outputs.* and environment.*."
                    : $"'{field}' reads {reference}; a target's connection reads outputs.*, "
                      + "environment.outputs.*, environment.* or environment.slot.*.");
        }
    }

    public override string ToString() =>
        $"{Level}:{Type}:{Method}{{{string.Join(",", Connection.Select(entry => $"{entry.Key}={entry.Value}"))}}}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Level;
        yield return Type;
        yield return Method;

        foreach (var (field, reference) in Connection)
            yield return $"{field}={reference}";
    }
}

/// <summary>What a generation's references are read against, for one level of one environment.</summary>
/// <param name="SlotName">Null for a foundation generation, which reads nothing of a slot.</param>
/// <param name="Outputs">What the generating level produced itself, read as <c>outputs.*</c>.</param>
public sealed record TargetGenerationContext(
    string EnvironmentName,
    string EnvironmentNamespace,
    string EnvironmentQualifiedName,
    string EnvironmentStage,
    string? SlotName,
    IReadOnlyDictionary<string, string> SlotDimensions,
    IReadOnlyDictionary<string, string> EnvironmentOutputs,
    IReadOnlyDictionary<string, string> Outputs);
