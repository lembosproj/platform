namespace Lembos.Platform.Worker.Workflows.Retention.Configuration;

/// <summary>Whether step transcripts are swept at all (ADR013).</summary>
/// <remarks>The platform contract's <c>transcripts:retention</c>, which the Orchestrator reads too.</remarks>
public sealed class TranscriptRetentionConfig : RetentionSweepConfig
{
    public const string SectionName = "Transcripts";

    protected override string Section => SectionName;
}
