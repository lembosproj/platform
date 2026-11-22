using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>How often the directory is reconciled.</summary>
public sealed class DirectorySyncScheduleConfig : IValidatableConfig
{
    public const string SectionName = "Directory:Schedule";

    /// <remarks>
    /// Fifteen minutes. A shorter interval spends more of the directory's request budget on an answer that rarely
    /// changes. A member whose sign-in cannot say they are a member waits up to one interval for an account (ADR010).
    /// </remarks>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The directory to reconcile, matching the external login provider name.</summary>
    public string Provider { get; set; } = "GitHub";

    public IEnumerable<string> Validate()
    {
        // Temporal rejects a non-positive interval outright, so the schedule would simply never be created —
        // a platform that starts cleanly and never syncs.
        if (Interval <= TimeSpan.Zero)
            yield return $"{SectionName}:Interval is {Interval}. It must be greater than zero.";

        // The provider is stored against every account this sync provisions, and matched on every run after.
        // Empty, it matches nothing — so the next run reads the whole roster as leavers.
        if (string.IsNullOrWhiteSpace(Provider))
            yield return $"{SectionName}:Provider is empty. It is the login provider each account is matched by.";
    }
}
