using Lembos.Core.Configuration;

namespace Lembos.Orchestrator.Infrastructure.Persistence;

/// <summary>How long audit entries are kept (ADR003).</summary>
/// <remarks>
/// The platform contract's <c>audit:retention</c>. The Worker reads it too, to know whether to register a sweep. This
/// service owns the age: it decides which entries are due and refuses to remove one that is not.
/// </remarks>
public sealed class AuditConfig : IValidatableConfig
{
    public const string SectionName = "Audit";

    /// <summary>How long an entry is kept, from when it was recorded. Zero keeps every one.</summary>
    /// <remarks>
    /// Zero here rather than the contract's default, so a host started without the contract removes nothing.
    /// </remarks>
    public TimeSpan Retention { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// How many of each entity's newest entries are kept whatever their age, except for workflows (releases included)
    /// and artifacts. Zero keeps none.
    /// </summary>
    public int KeepPerEntity { get; set; }

    public IEnumerable<string> Validate()
    {
        // A negative age would make every entry due the moment it was written, the sweep's own included.
        if (Retention < TimeSpan.Zero)
            yield return $"{SectionName}:Retention is {Retention}. It must be zero, to keep every entry, or more.";

        if (KeepPerEntity < 0)
            yield return $"{SectionName}:KeepPerEntity is {KeepPerEntity}. It must be zero, for no floor, or more.";
    }
}
