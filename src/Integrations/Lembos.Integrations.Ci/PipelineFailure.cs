namespace Lembos.Integrations.Ci;

/// <summary>
/// A refusal to report to the pipeline as it is: a summary, and the platform's own words below it.
/// </summary>
internal sealed class PipelineFailure(string summary, IReadOnlyList<string>? details = null) : Exception(summary)
{
    public IReadOnlyList<string> Details { get; } = details ?? [];
}
