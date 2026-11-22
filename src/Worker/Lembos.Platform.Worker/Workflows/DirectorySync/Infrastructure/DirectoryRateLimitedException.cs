using System.Globalization;
using System.Net;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>The directory asked the caller to come back later.</summary>
/// <remarks>
/// Kept apart from other failures because a rate limit clears on its own. The activity lets Temporal retry it with
/// backoff, and makes a refused credential non-retryable.
/// </remarks>
public sealed class DirectoryRateLimitedException(TimeSpan retryAfter, string message)
    : Exception(message)
{
    public TimeSpan RetryAfter { get; } = retryAfter;

    /// <summary>
    /// Throws when <paramref name="response"/> is a 429, reading how long to wait from whichever header the
    /// directory sends it in.
    /// </summary>
    /// <remarks>
    /// <c>Retry-After</c> where it is sent (Graph and GitLab send it). Otherwise the reset time that Okta and GitLab
    /// report in Unix seconds (<c>X-Rate-Limit-Reset</c>, <c>RateLimit-Reset</c>). One minute when none says.
    /// </remarks>
    public static void ThrowIfLimited(HttpResponseMessage response, string body, string directory)
    {
        if (response.StatusCode is not HttpStatusCode.TooManyRequests)
            return;

        TimeSpan? stated = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => ResetIn(response, "X-Rate-Limit-Reset") ?? ResetIn(response, "RateLimit-Reset")
        };

        var wait = stated is { } known && known > TimeSpan.Zero ? known : TimeSpan.FromMinutes(1);

        throw new DirectoryRateLimitedException(wait, $"{directory} applied a rate limit; retry after {wait:g}. {body}");
    }

    private static TimeSpan? ResetIn(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values)
        && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var resetAt)
            ? DateTimeOffset.FromUnixTimeSeconds(resetAt) - DateTimeOffset.UtcNow
            : null;
}
