namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How long ago something happened, in the words every page uses.
/// </summary>
/// <remarks>
/// One wording rather than five. Separate copies drift apart: "3 m ago" on a page, "3 min ago" in the timestamp beside
/// it, and a future instant that reads "just now" on one page and "scheduled" on the next.
/// <para>
/// The instant is UTC and so is "now", so the answer needs no time zone. <see cref="Timestamp"/> adds the reader's
/// local date for anything old enough that "40 d ago" stops being useful.
/// </para>
/// </remarks>
public static class RelativeTime
{
    /// <summary>"just now", "5 min ago", "3 h ago", "12 d ago", or "scheduled" for an instant ahead of now.</summary>
    public static string Ago(DateTimeOffset instant) => Ago(instant, DateTimeOffset.UtcNow);

    public static string Ago(DateTimeOffset instant, DateTimeOffset now)
    {
        var elapsed = now - instant;

        // A minute either side is clock skew between two machines, not a statement about the future. Beyond it,
        // a future instant is a grace running out or a scheduled window, and "just now" would misstate the one thing
        // it is there to say.
        if (elapsed < TimeSpan.FromMinutes(-1))
            return "scheduled";

        return elapsed switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalHours: < 1 } => $"{(int)elapsed.TotalMinutes} min ago",
            { TotalDays: < 1 } => $"{(int)elapsed.TotalHours} h ago",
            _ => $"{(int)elapsed.TotalDays} d ago"
        };
    }
}
