namespace Lembos.Core.Automation;

/// <summary>The status of one attempt of a workflow. A retry is the next attempt (ADR012).</summary>
public enum AttemptStatus
{
    Running = 1,

    /// <summary>Every group it ran ended, and none failed.</summary>
    Succeeded = 2,

    /// <summary>A step could not do its work. A check that ran and found a negative answer did not fail.</summary>
    Failed = 3,

    /// <summary>A person said no where policy asked for approval, and nothing failed.</summary>
    Rejected = 4,

    /// <summary>A person cancelled a group, and nothing failed or was rejected.</summary>
    Cancelled = 5,

    /// <summary>
    /// A newer release took a destination it waited for, and nothing failed or was rejected. Never retried.
    /// </summary>
    Superseded = 6
}
