using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.Retention.Configuration;

/// <summary>Whether one of the platform's retention sweeps is registered at all, and how often it looks.</summary>
/// <remarks>
/// The Orchestrator owns each age: it decides what is due and refuses what is not. So this worker takes from the
/// platform contract only whether there is an age, which decides whether there is a sweep to register.
/// </remarks>
public abstract class RetentionSweepConfig : IValidatableConfig
{
    /// <summary>The section this sweep's settings are read from, for the messages that name them.</summary>
    protected abstract string Section { get; }

    /// <summary>How long what this sweep removes is kept. Zero keeps everything, and registers no sweep.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.Zero;

    /// <remarks>
    /// Hourly by default: something is removed within the hour of falling due, and a sweep with nothing to do is one
    /// query.
    /// </remarks>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);

    public bool IsEnabled => Retention > TimeSpan.Zero;

    public IEnumerable<string> Validate()
    {
        if (Retention < TimeSpan.Zero)
            yield return $"{Section}:Retention is {Retention}. It must be zero, to keep everything, or more.";

        // Temporal refuses a non-positive interval, so the schedule would never be created — a platform that
        // starts cleanly and never sweeps.
        if (SweepInterval <= TimeSpan.Zero)
            yield return $"{Section}:SweepInterval is {SweepInterval}. It must be greater than zero.";
    }
}
