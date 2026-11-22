using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.Drift.Configuration;

/// <summary>Whether the drift sweep is registered at all, and how often it looks (ADR005).</summary>
/// <remarks>
/// The Orchestrator decides which placements are due. So this worker takes from the platform contract only whether
/// there is an interval, which decides whether there is a sweep to register.
/// </remarks>
public sealed class DriftSweepConfig : IValidatableConfig
{
    public const string SectionName = "Drift";

    /// <summary>
    /// How old a placement's latest drift check may be before it is checked again. Zero registers no sweep.
    /// </summary>
    public TimeSpan Interval { get; set; } = TimeSpan.Zero;

    /// <remarks>
    /// Hourly by default, and separate from the interval. With a six-hour interval, a sweep every six hours would find
    /// a placement checked a few seconds less than six hours ago not yet due, and check it twelve hours apart. A sweep
    /// every hour checks each placement within the hour of falling due, and a sweep with nothing to do is one query.
    /// </remarks>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);

    public bool IsEnabled => Interval > TimeSpan.Zero;

    public IEnumerable<string> Validate()
    {
        if (Interval < TimeSpan.Zero)
            yield return $"{SectionName}:Interval is {Interval}. It must be zero, to turn the sweep off, or more.";

        // Temporal refuses a non-positive interval, so the schedule would never be created — a platform that starts
        // cleanly and never checks.
        if (SweepInterval <= TimeSpan.Zero)
            yield return $"{SectionName}:SweepInterval is {SweepInterval}. It must be greater than zero.";
    }
}
