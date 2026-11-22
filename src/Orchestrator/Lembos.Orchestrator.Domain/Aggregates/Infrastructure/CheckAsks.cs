namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure;

/// <summary>Which asks for a connection check an answer closes (ADR018).</summary>
internal static class CheckAsks
{
    /// <summary>
    /// The ask that is still open after an answer. It is null when the answer came from a check asked for at or after
    /// the last ask, or from work that was not a check. It is the ask itself when the ask came in while the check ran.
    /// </summary>
    /// <remarks>
    /// An ask made while a check runs is about a change the check may not have seen. So it stays open after that
    /// check's answer, and the next check is made from it.
    /// </remarks>
    public static DateTimeOffset? Answered(DateTimeOffset? requestedAt, DateTimeOffset? askedUpTo) =>
        askedUpTo is { } upTo && requestedAt > upTo ? requestedAt : null;

    /// <summary>
    /// Closes the ask that the check made at <paramref name="upTo"/> was for, when the check ended without an answer.
    /// What stays open is what an answer would have left open.
    /// </summary>
    /// <returns>Whether an ask was open and was closed, so that the subject reports it.</returns>
    public static bool Close(DateTimeOffset? requestedAt, DateTimeOffset upTo, Action<DateTimeOffset?> keep)
    {
        var open = Answered(requestedAt, upTo);

        if (open == requestedAt)
            return false;

        keep(open);
        return true;
    }
}
