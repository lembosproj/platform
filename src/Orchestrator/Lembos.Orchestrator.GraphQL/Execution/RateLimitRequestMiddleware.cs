using System.Security.Claims;
using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using Lembos.Orchestrator.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>Charges each operation to its caller's window before it runs (see ADR009).</summary>
/// <remarks>
/// It runs after cost analysis, so a request the cost limits refused spends nothing.
/// <para>
/// The client id is read from the token's claims here, not carried by the Application's principal, because only the
/// transport asks it.
/// </para>
/// <para>
/// A request with no principal passes. Over HTTP the endpoint already refused it and counted its address. An executor
/// run without a caller (a test, the schema export) has nothing to charge.
/// </para>
/// </remarks>
internal static class RateLimitRequestMiddleware
{
    public const string Key = "Lembos.RateLimit";

    public static RequestDelegate Create(RequestDelegate next) => context =>
    {
        if (!context.IsWarmupRequest()
            && context.TryGetOperation(out var operation)
            && context.RequestServices.GetService<ICurrentPrincipal>()?.PrincipalId is { } principal)
        {
            context.RequestServices.GetRequiredService<PrincipalRateLimits>()
                .Admit(principal, ClientOf(context.Features.Get<UserState>()?.User), operation.Kind, Charge(context, operation));
        }

        return next(context);
    };

    /// <summary>
    /// The client the token was issued to: <c>client_id</c> as RFC 9068 names it, or <c>azp</c> where only that is
    /// present.
    /// </summary>
    private static string? ClientOf(ClaimsPrincipal? user) =>
        user?.FindFirst("client_id")?.Value ?? user?.FindFirst("azp")?.Value;

    /// <summary>A query's field cost, and each root change of a mutation.</summary>
    /// <remarks>
    /// A subscription has no window. Only the platform's own callers get the internal schema, and no window limits
    /// them (ADR009).
    /// </remarks>
    private static int Charge(RequestContext context, Operation operation) =>
        operation.Kind switch
        {
            OperationType.Query => Math.Max(
                OperationCost.MinimumCharge,
                (int)Math.Ceiling(context.GetCostMetrics().FieldCost)),
            OperationType.Mutation => Math.Max(1, operation.RootSelectionSet.Selections.Length),
            _ => 1
        };
}
