using System.Text.Json;
using System.Text.RegularExpressions;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class AuditEntriesTable
{
    [Parameter, EditorRequired] public IReadOnlyList<IAuditEntryFields> Items { get; set; } = [];

    /// <summary>
    /// The column that names what each entry is about. The log and a subject's trail hold entries about many things;
    /// one entity's own trail is about that entity only, and the column would repeat its name on every row.
    /// </summary>
    [Parameter] public bool ShowAbout { get; set; }

    /// <summary>The entries whose raw facts are open.</summary>
    private readonly HashSet<Guid> _expanded = [];

    private void Toggle(Guid id)
    {
        if (!_expanded.Remove(id))
            _expanded.Add(id);
    }

    /// <summary>
    /// The entity type as the domain spells it now. A few early rows were written in PascalCase —
    /// "ExecutionTarget" — and read as a different kind of thing without this.
    /// </summary>
    private static string Normalised(string entityType) =>
        Regex.Replace(entityType, "(?<=[a-z])([A-Z])", "-$1").ToLowerInvariant();

    /// <summary>The Portal kind an entry is about, matched by the type name the domain spells it with.</summary>
    private static EntityType? TypeFor(string entityType)
    {
        var type = Normalised(entityType);
        return EntityTypes.All.FirstOrDefault(kind =>
            string.Equals(kind.TypeName, type, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where a workflow's or a group execution's entry opens, as the server worked it out: the workflow on its
    /// subject's Activity, and the group in its attempt where the entry is about one. Null for any other entry, and for
    /// a subject the Portal has no page for.
    /// </summary>
    private static string? WorkflowHref(IAuditEntryFields entry) =>
        entry.Workflow is IAuditedWorkflowFields workflow && TypeFor(workflow.SubjectType) is { Built: true } subject
            ? workflow is { Attempt: { } attempt, GroupKey: { } group }
                ? WorkflowLinks.Group(subject.HrefFor(workflow.SubjectId), workflow.WorkflowId, attempt, group)
                : WorkflowLinks.Workflow(subject.HrefFor(workflow.SubjectId), workflow.WorkflowId)
            : null;

    /// <summary>
    /// The environment and slot that an environment-instance event names, read from its payload. Every such event
    /// carries both, and the instance itself has no page to link to.
    /// </summary>
    private static (Guid EnvironmentId, string Slot)? SlotOf(IAuditEntryFields entry)
    {
        if (Normalised(entry.EntityType) != "environment-instance" || string.IsNullOrWhiteSpace(entry.Payload))
            return null;

        try
        {
            using var document = JsonDocument.Parse(entry.Payload);
            var root = document.RootElement;

            return root.TryGetProperty("EnvironmentId", out var environment) && environment.TryGetGuid(out var id)
                   && root.TryGetProperty("SlotName", out var slot) && slot.GetString() is { Length: > 0 } name
                ? (id, name)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
