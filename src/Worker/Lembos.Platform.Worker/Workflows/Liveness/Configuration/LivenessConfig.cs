using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.Liveness.Configuration;

/// <summary>
/// When a group execution with a step running is checked against the Temporal workflows meant to be running it
/// (ADR012).
/// </summary>
public sealed class LivenessConfig : IValidatableConfig
{
    public const string SectionName = "Workflows:Liveness";

    /// <summary>
    /// How long a group with a step running may go unwritten before the sweep asks Temporal whether anything still runs
    /// it. Zero turns the sweep off.
    /// </summary>
    /// <remarks>
    /// Ten minutes by default. A tool heartbeats every minute, and an interrupted attempt waits out a grace of five
    /// minutes before the next worker takes it up. So a group quiet for ten minutes has either a tool still running,
    /// which the workflow's state shows, or nothing.
    /// </remarks>
    public TimeSpan QuietFor { get; set; } = TimeSpan.FromMinutes(10);

    /// <remarks>
    /// Every ten minutes by default, so a lost workflow is noticed within twenty minutes of falling quiet. A sweep with
    /// nothing to find is one query and no describes.
    /// </remarks>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(10);

    public bool IsEnabled => QuietFor > TimeSpan.Zero;

    public IEnumerable<string> Validate()
    {
        if (QuietFor < TimeSpan.Zero)
            yield return $"{SectionName}:QuietFor is {QuietFor}. It must be zero, to turn the sweep off, or more.";

        // Temporal refuses a non-positive interval, so the schedule would never be created — a platform that
        // starts cleanly and never looks.
        if (SweepInterval <= TimeSpan.Zero)
            yield return $"{SectionName}:SweepInterval is {SweepInterval}. It must be greater than zero.";
    }
}
