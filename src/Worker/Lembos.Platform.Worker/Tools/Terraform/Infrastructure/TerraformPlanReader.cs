using System.Text.Json;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>What a Terraform plan found, read the way Terraform's own summary counts it.</summary>
/// <remarks>
/// <b>The exit code says whether there are changes, not the counts.</b> <c>plan -detailed-exitcode</c> also exits 2 for
/// an output that would change, and no resource count shows that. The counts only say how much of the change is to
/// resources.
/// <para>
/// The counts follow Terraform's "to add, to change, to destroy" line. A replacement counts once as an add and once as
/// a destroy. A read, a no-op and a forget do not count. A reader compares these counts with that line, in the
/// transcript beside them.
/// </para>
/// </remarks>
internal static class TerraformPlanReader
{
    /// <param name="planJson">
    /// The saved plan as <c>show -json</c> renders it, or null when it could not be shown.
    /// </param>
    public static PlanFindings Of(bool hasChanges, string? planJson)
    {
        if (ResourceChanges(planJson) is not { } changes)
            return new PlanFindings(hasChanges, null, null, null);

        var (add, change, destroy) = (0, 0, 0);

        foreach (var (_, actions, _) in changes)
        {
            if (actions.Contains("create"))
                add++;

            if (actions.Contains("delete"))
                destroy++;

            if (actions is ["update"])
                change++;
        }

        var (listed, omitted) = PlannedChange.Bounded(changes
            .Select(resource => ActionOf(resource) is { } action ? new PlannedChange(resource.Address, action) : null)
            .OfType<PlannedChange>());

        return new PlanFindings(
            hasChanges, add, change, destroy, TerraformPlanFingerprintResolver.Of(changes), listed, omitted);
    }

    /// <summary>
    /// What Terraform's actions do to a resource. It is null for actions that change nothing — a read, a no-op, a
    /// forget — and for actions this reader does not know. A reader finds those in the transcript.
    /// </summary>
    /// <remarks>
    /// An import is listed as an import only when it changes nothing else: Terraform plans it as a no-op. Where it also
    /// updates the resource, because the module differs from what stands, or replaces it, as a person asked, the row
    /// lists that action, so approval sees the destroy a replacement makes. The import itself is in the fingerprint.
    /// </remarks>
    internal static ChangeAction? ActionOf(ResourceChange change) =>
        change.Importing ? ActionOf(change.Actions) ?? ChangeAction.Import : ActionOf(change.Actions);

    internal static ChangeAction? ActionOf(IReadOnlyList<string> actions) => actions switch
    {
        ["create"] => ChangeAction.Create,
        ["update"] => ChangeAction.Update,
        ["delete"] => ChangeAction.Delete,
        ["delete", "create"] or ["create", "delete"] => ChangeAction.Replace,
        _ => null
    };

    /// <summary>
    /// Each resource the plan lists under <c>resource_changes</c>, with its actions in Terraform's order. It is null
    /// for a document that this reader cannot read.
    /// </summary>
    internal static IReadOnlyList<ResourceChange>? ResourceChanges(string? planJson)
    {
        if (string.IsNullOrWhiteSpace(planJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(planJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            // A plan with nothing in it carries no list at all, rather than an empty one.
            if (!document.RootElement.TryGetProperty("resource_changes", out var listed))
                return [];

            List<ResourceChange> changes = [];

            foreach (var resource in listed.EnumerateArray())
            {
                if (!resource.TryGetProperty("change", out var planned) || !planned.TryGetProperty("actions", out var actions))
                    continue;

                var address = resource.TryGetProperty("address", out var named) ? named.GetString() : null;

                changes.Add(new ResourceChange(
                    address ?? string.Empty,
                    [.. actions.EnumerateArray().Select(action => action.GetString() ?? string.Empty)],
                    Importing: planned.TryGetProperty("importing", out var importing) && importing.ValueKind == JsonValueKind.Object));
            }

            return changes;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>One resource a plan lists, by its address, and what the plan would do to it.</summary>
/// <param name="Actions">
/// Terraform's actions in its order: <c>["delete","create"]</c> replaces by destroying first.
/// </param>
/// <param name="Importing">Whether the plan imports it into the state where it already stands (ADR012).</param>
internal sealed record ResourceChange(string Address, IReadOnlyList<string> Actions, bool Importing = false);
