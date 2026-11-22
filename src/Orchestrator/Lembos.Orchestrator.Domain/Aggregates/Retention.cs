using System.Globalization;

namespace Lembos.Orchestrator.Domain.Aggregates;

/// <summary>
/// How a retention policy is written in the record of what it removed: a step's transcript (ADR013), or a batch of
/// audit entries (ADR003).
/// </summary>
/// <remarks>
/// Written from the age it was applied with, not by name, so the record still says what was in force after the
/// setting changes. One definition, so the two sweeps cannot word one age in two ways.
/// </remarks>
public static class Retention
{
    /// <summary>The policy as the record of a removal carries it: <c>Kept for 90 days</c>.</summary>
    public static string Describe(TimeSpan keptFor) => $"Kept for {Age(keptFor)}";

    /// <summary>The age alone, such as <c>90 days</c> or <c>12 hours</c>, for a sentence of the caller's own.</summary>
    public static string Age(TimeSpan keptFor) =>
        keptFor.TotalDays >= 1
            ? Count(keptFor.TotalDays, "day")
            : Count(keptFor.TotalHours, "hour");

    /// <summary>The instant an age reaches back to from <paramref name="now"/>.</summary>
    public static DateTimeOffset Cutoff(TimeSpan keptFor, DateTimeOffset now) => now - keptFor;

    private static string Count(double amount, string unit)
    {
        var whole = (long)Math.Round(amount, MidpointRounding.AwayFromZero);
        return $"{whole.ToString(CultureInfo.InvariantCulture)} {unit}{(whole == 1 ? string.Empty : "s")}";
    }
}
