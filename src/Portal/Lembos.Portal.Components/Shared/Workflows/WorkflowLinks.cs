using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// Addresses on a subject's Activity tab: the rows, narrowed and paged, and one workflow's details beside them.
/// </summary>
/// <remarks>
/// What is in view lives in the address (ADR017), so a notification, the home page or an email opens the same workflow,
/// group and step on every screen, and a reload keeps them.
/// </remarks>
public static class WorkflowLinks
{
    /// <summary>The workflow open beside the rows.</summary>
    public const string WorkflowParam = "workflow";

    /// <summary>Which attempt of the workflow is shown. Absent for its latest attempt.</summary>
    public const string AttemptParam = "attempt";

    /// <summary>The step group open under the graph, by its key.</summary>
    public const string GroupParam = "group";

    /// <summary>The step open in that group, by its key.</summary>
    public const string StepParam = "step";

    /// <summary>The kind of work the rows are narrowed to, as the list pages name a facet.</summary>
    public const string TypeParam = "type";

    /// <summary>The status of the rows' latest attempts, as the list pages name a facet.</summary>
    public const string StatusParam = "status";

    public const string PageParam = "page";

    /// <summary>A subject's Activity tab.</summary>
    public static string Activity(string subjectHref) => $"{subjectHref}?tab={TabKeys.Activity}";

    /// <summary>
    /// A subject's Activity tab with one workflow open. The details pick which of its groups and steps are open.
    /// </summary>
    public static string Workflow(string subjectHref, Guid workflowId) =>
        $"{Activity(subjectHref)}&{WorkflowParam}={workflowId}";

    /// <summary>
    /// One group of a workflow, in the attempt it ran in. A figure about one piece of work opens this address.
    /// </summary>
    public static string Group(string subjectHref, Guid workflowId, int attempt, string groupKey) =>
        $"{Workflow(subjectHref, workflowId)}&{AttemptParam}={attempt}&{GroupParam}={Uri.EscapeDataString(groupKey)}";

    /// <summary>
    /// One piece of work, as a list names it, opened where it is followed. That is its subject's Activity tab, open on
    /// its group. Null where the Portal has no page for its subject.
    /// </summary>
    public static string? Of(IGroupExecutionSummaryFields work) =>
        EntityTypes.All.FirstOrDefault(type => type.TypeName == work.SubjectType && type.Built) is { } subject
            ? Group(subject.HrefFor(work.SubjectId), work.WorkflowId, work.Attempt, work.GroupKey)
            : null;
}
