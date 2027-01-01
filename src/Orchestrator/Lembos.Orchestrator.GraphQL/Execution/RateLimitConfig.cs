using Lembos.Core.Authorization;
using Lembos.Core.Configuration;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// How much a caller outside the platform may ask of this API in a window, and how much an address may fail to
/// authenticate.
/// </summary>
/// <remarks>
/// The platform's own callers are not limited. Windows are per principal and counted by each replica (ADR009).
/// </remarks>
public sealed class RateLimitConfig : IValidatableConfig
{
    public const string SectionName = "RateLimit";

    /// <summary>The client the Portal signs people in through. No browser is ever given its tokens (ADR009).</summary>
    public const string PortalClientId = "portal";

    /// <summary>
    /// What a request from the Portal's query console is charged as. It is not exempt, so a query a person types
    /// there spends their windows like any script of theirs. An operator may still exempt it by this name.
    /// </summary>
    public const string PortalConsoleClientId = "portal-console";

    /// <summary>
    /// What a caller's queries may cost in a window: a sum of field cost, each query charged at least
    /// <see cref="OperationCost.MinimumCharge"/>.
    /// </summary>
    /// <remarks>300,000 a minute is sixty queries at <see cref="OperationCost.Maximum"/>.</remarks>
    public RateLimitWindow QueryCost { get; set; } = new() { PermitLimit = 300_000 };

    /// <summary>
    /// What an AI agent's queries may cost in a window, for each person it acts for. It is counted apart from the
    /// person's own <see cref="QueryCost"/>, so an agent never uses up what their scripts may spend (ADR009).
    /// </summary>
    public RateLimitWindow AgentQueryCost { get; set; } = new() { PermitLimit = 150_000 };

    /// <summary>
    /// How many changes a caller may make in a window, counted by root field. An agent's are counted apart from its
    /// person's.
    /// </summary>
    /// <remarks>
    /// 120 a minute: a pipeline that registers an artifact and triggers a release makes a few changes per run.
    /// </remarks>
    public RateLimitWindow Mutations { get; set; } = new() { PermitLimit = 120 };

    /// <summary>
    /// Requests from one address that end without a principal: no token, or a token Identity does not accept.
    /// </summary>
    /// <remarks>
    /// Checked before authentication, so a spent address sends Identity no more tokens (ADR009). Sixty a minute lets a
    /// client whose token expired fail a few times before it refreshes.
    /// </remarks>
    public RateLimitWindow Unauthenticated { get; set; } = new() { PermitLimit = 60 };

    /// <summary>Clients whose tokens are not limited, beside the Portal and the platform's own accounts.</summary>
    /// <remarks>By client id, the unit Identity issues tokens to.</remarks>
    public List<string> ExemptClients { get; set; } = [];

    /// <summary>Whether a caller is the platform itself or a client an operator exempted, so not limited.</summary>
    /// <param name="clientId">
    /// The client the token was issued to. A delegated token names the account that exchanged it (ADR009).
    /// </param>
    public bool Exempts(Guid principal, string? clientId) =>
        BuiltInServiceAccounts.Declares(principal)
        || (clientId is { Length: > 0 }
            && (string.Equals(clientId, PortalClientId, StringComparison.Ordinal)
                || BuiltInServiceAccounts.ForClient(clientId) is { RequiresDelegation: false }
                || ExemptClients.Contains(clientId, StringComparer.Ordinal)));

    /// <summary>Whether the client is the AI Agent Runner, so the request is an agent's, for a person.</summary>
    public static bool IsAgent(string? clientId) =>
        string.Equals(clientId, BuiltInServiceAccounts.AgentRunner.ClientId, StringComparison.Ordinal);

    public IEnumerable<string> Validate()
    {
        foreach (var (window, name) in new[] { (QueryCost, nameof(QueryCost)), (AgentQueryCost, nameof(AgentQueryCost)) })
        {
            foreach (var failure in window.Validate($"{SectionName}:{name}"))
                yield return failure;

            // A query is admitted only when the window has room for all of its cost at once, so a window smaller
            // than the most a query may cost refuses the most expensive request for ever rather than slowing it.
            if (window.PermitLimit is > 0 and < OperationCost.Maximum)
            {
                yield return $"{SectionName}:{name}:PermitLimit is {window.PermitLimit}. It must be at "
                             + $"least {OperationCost.Maximum}, the most one query may cost, or that query is never admitted.";
            }
        }

        foreach (var failure in Mutations.Validate($"{SectionName}:{nameof(Mutations)}")
                     .Concat(Unauthenticated.Validate($"{SectionName}:{nameof(Unauthenticated)}")))
            yield return failure;

        if (ExemptClients.Any(string.IsNullOrWhiteSpace))
            yield return $"{SectionName}:{nameof(ExemptClients)} names an empty client id, which exempts nobody.";
    }
}
