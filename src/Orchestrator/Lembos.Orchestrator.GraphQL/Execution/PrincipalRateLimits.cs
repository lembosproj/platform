using System.Threading.RateLimiting;
using HotChocolate.Language;
using Lembos.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>Every limited caller's windows, for as long as this process runs.</summary>
/// <remarks>
/// Keyed on the principal, not the address, because a Portal pod is one address for everybody on it (ADR009).
/// <para>
/// Fixed windows with no queue. A caller over the limit is told when to come back, not held on a thread, which would
/// make the limiter the thing that runs out. The limiter drops an idle partition, so the set does not grow with every
/// principal that ever called.
/// </para>
/// </remarks>
internal sealed class PrincipalRateLimits : IDisposable
{
    private readonly RateLimitConfig _config;
    private readonly ILogger<PrincipalRateLimits> _logger;
    private readonly PartitionedRateLimiter<Guid> _queries;
    private readonly PartitionedRateLimiter<Guid> _mutations;

    public PrincipalRateLimits(RateLimitConfig config, ILogger<PrincipalRateLimits> logger)
    {
        _config = config;
        _logger = logger;
        _queries = Partitioned(config.QueryCost);
        _mutations = Partitioned(config.Mutations);
    }

    /// <summary>
    /// Spends <paramref name="charge"/> of the principal's window for the operation, or refuses it. A caller the
    /// windows do not apply to always passes.
    /// </summary>
    /// <param name="clientId">The client the token was issued to. It tells whether a caller is the platform's.</param>
    /// <exception cref="RateLimitedException">The window has no room for it, or never could have.</exception>
    public void Admit(Guid principal, string? clientId, OperationType operation, int charge)
    {
        if (_config.Exempts(principal, clientId))
            return;

        var window = WindowFor(operation);

        // More than a whole window holds is never admitted, so saying "wait" would be a lie: twenty-one hundred
        // aliased changes in one document are refused as too many for one request.
        if (charge > window.PermitLimit)
        {
            _logger.LogWarning(
                "Rate limit refused a {Operation} of {Charge} from principal {PrincipalId} through {ClientId}: more than a whole window of {PermitLimit}.",
                operation, charge, principal, clientId, window.PermitLimit);

            throw new RateLimitedException(TooLarge(operation, charge, window.PermitLimit), retryAfter: null);
        }

        using var lease = LimiterFor(operation).AttemptAcquire(principal, charge);

        if (lease.IsAcquired)
            return;

        TimeSpan? wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : null;
        var refused = new RateLimitedException(Spent(operation, wait), wait);

        _logger.LogWarning(
            "Rate limit refused a {Operation} of {Charge} from principal {PrincipalId} through {ClientId}; its window has room again in {RetryAfter}s.",
            operation, charge, principal, clientId, refused.RetryAfterSeconds);

        throw refused;
    }

    private RateLimitWindow WindowFor(OperationType operation) =>
        operation switch
        {
            OperationType.Mutation => _config.Mutations,
            _ => _config.QueryCost
        };

    private PartitionedRateLimiter<Guid> LimiterFor(OperationType operation) =>
        operation switch
        {
            OperationType.Mutation => _mutations,
            _ => _queries
        };

    private static PartitionedRateLimiter<Guid> Partitioned(RateLimitWindow window) =>
        PartitionedRateLimiter.Create<Guid, Guid>(principal =>
            RateLimitPartition.GetFixedWindowLimiter(principal, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = window.PermitLimit,
                Window = window.Window,
                QueueLimit = 0
            }));

    /// <summary>What was spent and when the window has room again, in words a page shows the reader.</summary>
    private static string Spent(OperationType operation, TimeSpan? wait)
    {
        var what = operation switch
        {
            OperationType.Mutation => "made too many changes",
            _ => "made too many reads"
        };

        var when = RateLimitedException.SecondsOf(wait) switch
        {
            null => "shortly",
            1 => "in a second",
            var seconds => $"in {seconds} seconds"
        };

        return $"This account has {what} in a short time. Try again {when}.";
    }

    private static string TooLarge(OperationType operation, int charge, int permitLimit) =>
        operation switch
        {
            OperationType.Mutation =>
                $"One request may make at most {permitLimit} changes, and this one makes {charge}. Send them in smaller requests.",
            _ =>
                $"This request costs {charge}, more than this account may spend in a window ({permitLimit}). Ask for less in one request."
        };

    public void Dispose()
    {
        _queries.Dispose();
        _mutations.Dispose();
    }
}
