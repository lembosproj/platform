namespace Lembos.Platform.Worker.Workflows.Retention.Configuration;

/// <summary>Whether audit entries are swept at all (ADR003).</summary>
/// <remarks>The platform contract's <c>audit:retention</c>, which the Orchestrator reads too.</remarks>
public sealed class AuditRetentionConfig : RetentionSweepConfig
{
    public const string SectionName = "Audit";

    protected override string Section => SectionName;
}
