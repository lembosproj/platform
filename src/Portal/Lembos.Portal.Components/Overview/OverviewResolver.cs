using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Overview;

/// <summary>One line on the home page: what it is, where to act on it, and when it happened.</summary>
/// <param name="Tone">A colour only for the exception. A failure is red, and everything else is shown plainly.</param>
public sealed record OverviewItem(
    string Title, string? Detail, string Href, DateTimeOffset? When, string Icon, Color Tone = Color.Default);

/// <summary>
/// What the home page shows of the work on what the reader's groups own. Each failing piece of work is a line that
/// opens it.
/// </summary>
/// <remarks>
/// The server decides which work is failing. It is the last work at each instance, where that work failed. So a
/// failure followed by a success at the same place is history and is not listed. What waits on the reader's decision
/// comes from their inbox (ADR019) and is not worked out here.
/// </remarks>
public static class OverviewResolver
{
    /// <summary>The failing work, newest first, each as a line that opens it where it is acted on.</summary>
    public static IReadOnlyList<OverviewItem> Failures(IEnumerable<IGroupExecutionSummaryFields> failing) =>
        [.. failing.Select(work => Describe(work) with { Tone = Color.Error })];

    private static OverviewItem Describe(IGroupExecutionSummaryFields work)
    {
        var environment = work.EnvironmentName ?? "an environment";
        var slot = work.SlotName ?? string.Empty;
        var teardown = work.WorkflowType is WorkflowType.Teardown or WorkflowType.Drain;

        var (what, detail, href, icon) = work.InstanceType switch
        {
            InstanceType.Component => (
                $"{(teardown ? "uninstall" : "roll out")} {work.SubjectName ?? "a component"}",
                $"to {environment} · {slot}",
                WorkflowLinks.Group(EntityTypes.Components.HrefFor(work.SubjectId), work.WorkflowId, work.Attempt, work.GroupKey),
                LembosIcons.Rollout),
            InstanceType.Resource => (
                $"{(teardown ? "decommission" : "provision")} {work.SubjectName ?? "a resource"}",
                $"into {environment} · {slot}",
                WorkflowLinks.Group(EntityTypes.Resources.HrefFor(work.SubjectId), work.WorkflowId, work.Attempt, work.GroupKey),
                LembosIcons.Resource),
            InstanceType.Foundation => (
                $"{(teardown ? "tear down" : "build")} the {environment} foundation",
                (string?)null,
                EnvironmentLinks.Group(work.EnvironmentId ?? work.SubjectId, work.WorkflowId, work.Attempt, work.GroupKey),
                LembosIcons.Environment),
            _ => (
                $"{(teardown ? "tear down" : "build")} slot {slot} of {environment}",
                (string?)null,
                EnvironmentLinks.Group(work.EnvironmentId ?? work.SubjectId, work.WorkflowId, work.Attempt, work.GroupKey),
                LembosIcons.Slot)
        };

        return new OverviewItem($"Failed: {what}", detail, href, work.EndedAt ?? work.ReachedAt, icon);
    }
}
