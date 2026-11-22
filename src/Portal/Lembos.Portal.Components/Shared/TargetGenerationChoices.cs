using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What a blueprint's target generation may say, read from the server's rules for each type of target (ADR011): the
/// types that are reached by exchanging a parent's credential, the ways they are reached, and the connection fields
/// that each way gives the target.
/// </summary>
/// <remarks>
/// The choices are read from the rules, not written out here, so a new exchange is offered with no change to the
/// Portal. A generated target stores no credential, so a way that holds one is never offered.
/// </remarks>
public sealed class TargetGenerationChoices(IReadOnlyList<IExecutionTargetTypeRulesFields> types)
{
    /// <summary>The types that a generated target may be: those with a way to be reached by exchange.</summary>
    public IReadOnlyList<string> Types =>
        [.. types.Where(type => Exchanges(type).Any()).Select(type => type.Type.ToString())];

    /// <summary>The ways a generated target of <paramref name="type"/> is reached, each an exchange.</summary>
    public IReadOnlyList<string> MethodsFor(string? type) =>
        [.. types.Where(rules => rules.Type.ToString() == type).SelectMany(Exchanges).Select(method => method.Method.ToString())];

    /// <summary>
    /// The connection fields that a target of the type, reached by the method, is given. The generation maps exactly
    /// these fields.
    /// </summary>
    public IReadOnlyList<string> FieldsFor(string? type, string? method) =>
        types.Where(rules => rules.Type.ToString() == type)
            .SelectMany(Exchanges)
            .FirstOrDefault(rules => rules.Method.ToString() == method)?.GeneratedFields ?? [];

    private static IEnumerable<ICredentialMethodRulesFields> Exchanges(IExecutionTargetTypeRulesFields type) =>
        type.Methods.OfType<ICredentialMethodRulesFields>().Where(method => method.ExchangesFrom is not null);

    /// <summary>
    /// What each field is, for the helper text beside it. A field that the server adds is shown by its name alone.
    /// </summary>
    public static string Describe(string field) => field switch
    {
        "serverUrl" => "The API server. Usually environment.outputs.cluster_endpoint.",
        "certificateAuthority" => "The cluster CA, base64. Usually environment.outputs.cluster_ca.",
        "clusterName" => "What the token is bound to. Usually environment.outputs.cluster_name.",
        "region" => "Where the cluster is. environment.slot.dimensions.region, once the version requires it, or an output.",
        "namespace" => "Where a rollout installs. For a slot-level target, outputs.namespace.",
        _ => string.Empty
    };
}
