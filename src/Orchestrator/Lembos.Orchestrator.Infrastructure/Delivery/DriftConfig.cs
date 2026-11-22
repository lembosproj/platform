using Lembos.Core.Configuration;

namespace Lembos.Orchestrator.Infrastructure.Delivery;

/// <summary>How often a live placement is checked for drift (ADR005).</summary>
/// <remarks>
/// The contract's <c>drift:interval</c>. The Worker reads it too, to know whether to register a sweep.
/// </remarks>
public sealed class DriftConfig : IValidatableConfig
{
    public const string SectionName = "Drift";

    /// <summary>How old the latest drift check may be before the sweep checks again. Zero turns it off.</summary>
    /// <remarks>
    /// Zero rather than the contract's default, so a host started without the contract checks nothing.
    /// </remarks>
    public TimeSpan Interval { get; set; } = TimeSpan.Zero;

    public IEnumerable<string> Validate()
    {
        // A negative interval would make every placement due the moment it was checked.
        if (Interval < TimeSpan.Zero)
            yield return $"{SectionName}:Interval is {Interval}. It must be zero, to turn the sweep off, or more.";
    }
}
