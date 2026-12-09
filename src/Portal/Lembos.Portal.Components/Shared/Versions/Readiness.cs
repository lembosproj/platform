using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Versions;

/// <summary>
/// What a version page shows of a draft's readiness. The server works out readiness (ADR017), and the page only draws
/// it.
/// </summary>
public static class Readiness
{
    /// <summary>
    /// What the Publish action says while it is held back: the first blocked section, or else the first one waiting on
    /// the platform. A waiting section is worded as waiting, because nothing about it is wrong. Null when nothing holds
    /// publishing back.
    /// </summary>
    public static string? Blocker(IEnumerable<IReadinessSectionFields>? sections)
    {
        var all = sections?.ToList() ?? [];

        return all.FirstOrDefault(section => section.Status == ReadinessStatus.Blocked) is { } blocked
            ? $"{blocked.Section}: {blocked.Note}"
            : all.FirstOrDefault(section => section.Status == ReadinessStatus.Pending) is { } pending
                ? $"Waiting: {pending.Section}: {pending.Note}"
                : null;
    }
}
