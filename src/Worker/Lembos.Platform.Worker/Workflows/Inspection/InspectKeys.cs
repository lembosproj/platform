namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>The group and step keys the Orchestrator lays an inspect out with.</summary>
/// <remarks>
/// A copy of the Orchestrator's <c>InspectWorkflow.GroupKeys</c> and <c>StepKeys</c>, since the worker references
/// nothing of its domain. A key that drifted is no error: the last sweep ends its step as not reached.
/// </remarks>
internal static class InspectKeys
{
    /// <summary>An inspect's one group.</summary>
    public const string Read = "read";

    /// <summary>Started by the worker before it fetches; the Orchestrator completes it with the first part.</summary>
    public const string Fetch = "fetch";
}
