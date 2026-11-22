namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>A caller has spent a window, or asked in one request for more than a whole window holds.</summary>
/// <remarks>
/// Thrown from the request pipeline, not answered there, so it reaches the caller through
/// <see cref="OrchestratorErrorFilter"/> like every other refusal.
/// </remarks>
/// <param name="retryAfter">When the window has room again; null when waiting would not help.</param>
internal sealed class RateLimitedException(string message, TimeSpan? retryAfter) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>Whole seconds, at least one, for the header and the error extension.</summary>
    public int? RetryAfterSeconds => SecondsOf(RetryAfter);

    /// <summary>Rounded up, because a caller told to come back a moment early is refused again.</summary>
    public static int? SecondsOf(TimeSpan? wait) =>
        wait is { } until ? Math.Max(1, (int)Math.Ceiling(until.TotalSeconds)) : null;
}
