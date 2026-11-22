using System.ComponentModel.DataAnnotations;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>
/// How the last read of the directory went, as the Worker's sync reported it. A sign-in refused for having no account
/// can then say whether one is on its way or the directory has stopped being read (ADR010).
/// </summary>
/// <remarks>
/// Told by the sync rather than asked of the Orchestrator at sign-in, so the refusal costs no call to another service
/// and still answers while the Orchestrator does not. One row per provider; the sync reads one.
/// </remarks>
public class DirectoryStatus
{
    /// <summary>The sign-in provider the directory is read through, as accounts are linked by.</summary>
    [Key]
    [MaxLength(64)]
    public required string Provider { get; set; }

    /// <summary>Whether the last read listed the roster.</summary>
    public bool Healthy { get; set; }

    /// <summary>
    /// Why the last read failed. Never shown to the person refused — it is the administrators' to read.
    /// </summary>
    [MaxLength(2000)]
    public string? Message { get; set; }

    public DateTimeOffset ReadAt { get; set; }

    /// <summary>When the roster was last read whole: the newest account a person can expect to have.</summary>
    public DateTimeOffset? LastHealthyAt { get; set; }
}
