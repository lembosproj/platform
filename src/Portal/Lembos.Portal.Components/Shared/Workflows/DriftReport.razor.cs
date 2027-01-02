using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class DriftReport : ComponentBase
{
    /// <summary>
    /// What the check read: the resources that changed or are gone, and the rest, which are unchanged.
    /// </summary>
    [Parameter, EditorRequired] public IDriftReportFields Report { get; set; } = null!;

    /// <summary>
    /// One resource as the list shows it, changed or not. <see cref="Drifted"/> is set where it changed.
    /// </summary>
    internal sealed record Row(string Address, IDriftedResourceFields? Drifted, IUnchangedResourceFields? Unchanged);

    /// <summary>
    /// Every resource the check named. What changed outside Lembos comes first, as Terraform lists it. Then comes what
    /// changed only where a rule leaves the change out, then the rest. Each part is in address order.
    /// </summary>
    internal IReadOnlyList<Row> Rows { get; private set; } = [];

    protected override void OnParametersSet() =>
        Rows =
        [
            .. Report.Drifted.Cast<IDriftedResourceFields>()
                .OrderBy(resource => resource.Address, StringComparer.Ordinal)
                .Select(resource => new Row(resource.Address, resource, null)),
            .. Report.Unchanged.Cast<IUnchangedResourceFields>()
                .OrderBy(resource => resource.LeftOut.Count == 0)
                .ThenBy(resource => resource.Address, StringComparer.Ordinal)
                .Select(resource => new Row(resource.Address, null, resource))
        ];

    /// <summary>
    /// How many changed outside Lembos, and how many resources were checked in all. For example: "1 changed outside
    /// Lembos. 4 resources checked."
    /// </summary>
    internal string Summary
    {
        get
        {
            var changed = Report.Drifted.Count + Report.Omitted;
            var checkedInAll = changed + Report.Unchanged.Count + Report.UnchangedOmitted;
            var notCounted = Report.Unchanged.Cast<IUnchangedResourceFields>().Count(resource => resource.LeftOut.Count > 0);
            var said = changed == 0 ? "Nothing was changed outside Lembos." : $"{changed} changed outside Lembos.";

            if (notCounted > 0)
                said += $" {notCounted} changed only where a rule leaves it out or the provider alone sets it, so {(notCounted == 1 ? "it is" : "they are")} not counted.";

            // A check made before the unchanged were listed names only what changed, so how many it read is not known.
            return checkedInAll == changed
                ? said
                : $"{said} {checkedInAll} {(checkedInAll == 1 ? "resource" : "resources")} checked.";
        }
    }

    /// <summary>
    /// What a drift check found of one resource, as one word. It is "drifted", or "deleted" where the resource was
    /// found gone, or "extra" for an object that is marked as the release's but that the release does not install. It is
    /// "not in the state" for a resource the latest deployment left, which the state no longer records.
    /// </summary>
    internal static string Heading(IDriftedResourceFields resource) => resource.Change switch
    {
        DriftChange.Gone => "deleted",
        DriftChange.Extra => "extra",
        DriftChange.OutsideState => "not in the state",
        _ => "drifted"
    };

    /// <summary>
    /// The heading over the side that shows what the tool left: a module's state, or a chart's release.
    /// </summary>
    internal static string HeldIn(IKubernetesObjectFields? kubernetes) => kubernetes is null ? "In the state" : "In the release";

    /// <summary>
    /// The syntax the values are written in. A chart's objects are YAML, and a module's resources are written as
    /// Terraform writes them.
    /// </summary>
    internal static string SyntaxOf(IKubernetesObjectFields? kubernetes) => kubernetes is null ? "hcl" : "yaml";

    /// <summary>
    /// Both sides of a drifted resource. A chart's object is shown whole, as YAML. An extra object has nothing on the
    /// release's side, and a deleted one has nothing on the side that was found. A module's resource is shown as
    /// Terraform writes it. Each side shows a sensitive attribute as "(sensitive value)". The side that was found marks
    /// it as changed where it changed, as Terraform marks it. Null where the values were not kept.
    /// </summary>
    internal static (string Before, string After)? Sides(IDriftedResourceFields resource)
    {
        if (resource.Kubernetes is not null)
        {
            return (resource.Change, resource.Before, resource.After) switch
            {
                (DriftChange.Extra, _, { } found) => (string.Empty, YamlText.Document(found)),
                (DriftChange.Gone, { } held, _) => (YamlText.Document(held), string.Empty),
                (_, { } held, { } found) => (YamlText.Document(held), YamlText.Document(found)),
                _ => null
            };
        }

        if (resource.Before is null)
            return null;

        IReadOnlyList<string> sensitive = resource.Sensitive;

        var before = TerraformText.Block(
            [.. TerraformText.Members(resource.Before), .. sensitive.Select(name => KeyValuePair.Create(name, TerraformText.SensitiveValue))]);

        var after = resource.Change is DriftChange.Gone or DriftChange.OutsideState
            ? string.Empty
            : TerraformText.Block(
            [
                .. TerraformText.Members(resource.After),
                .. sensitive.Select(name => KeyValuePair.Create(
                    name,
                    resource.Attributes.Contains(name) ? $"{TerraformText.SensitiveValue} # changed" : TerraformText.SensitiveValue))
            ]);

        return (before, after);
    }

    /// <summary>
    /// Both sides of a resource that changed only where a rule leaves the change out. They are what its tool left
    /// against what was found, written as <see cref="Sides"/> writes them. Null where nothing changed, or where the
    /// values were not kept.
    /// </summary>
    internal static (string Before, string After)? Sides(IUnchangedResourceFields resource)
    {
        if (resource.LeftOut.Count == 0 || resource.Before is not { } before || resource.Values is not { } found)
            return null;

        if (resource.Kubernetes is not null)
            return (YamlText.Document(before), YamlText.Document(found));

        IReadOnlyList<string> sensitive = resource.Sensitive;

        return (
            TerraformText.Block([.. TerraformText.Members(before), .. sensitive.Select(name => KeyValuePair.Create(name, TerraformText.SensitiveValue))]),
            TerraformText.Block([.. TerraformText.Members(found), .. sensitive.Select(name => KeyValuePair.Create(name, TerraformText.SensitiveValue))]));
    }

    /// <summary>
    /// Why a change is not counted, one sentence for each rule. For example: "The blueprint version leaves
    /// desired_capacity out of every aws_autoscaling_group, since something other than the module is meant to change
    /// it."
    /// </summary>
    internal static IReadOnlyList<(string Rule, IReadOnlyList<string> Paths)> NotCounted(Row row) =>
    [
        .. LeftOutOf(row).Where(change => !change.ReadOnly)
            .GroupBy(change => change.Rule, StringComparer.Ordinal)
            .Select(rule => (rule.Key, (IReadOnlyList<string>)[.. rule.Select(change => change.Path)]))
    ];

    /// <summary>
    /// What changed that the provider alone sets, so no apply would change it back: "latest_restorable_time is read
    /// only". Not counted, and said apart from a blueprint's rules, which the reader can change.
    /// </summary>
    internal static IReadOnlyList<string> ReadOnlyChanged(Row row) =>
        [.. LeftOutOf(row).Where(change => change.ReadOnly).Select(change => change.Path)];

    private static IEnumerable<ILeftOutChangeFields> LeftOutOf(Row row) =>
        row.Drifted?.LeftOut.Cast<ILeftOutChangeFields>() ?? row.Unchanged?.LeftOut.Cast<ILeftOutChangeFields>() ?? [];

    /// <summary>
    /// What the field belongs to, as a rule's reason names it: "the chart" or "the module". The reason says that
    /// something other than it changes the field.
    /// </summary>
    internal static string OwnerOf(Row row) =>
        (row.Drifted?.Kubernetes ?? (object?)row.Unchanged?.Kubernetes) is null ? "the module" : "the chart";

    /// <summary>
    /// What an unchanged resource holds. A chart's object is shown as YAML, and a module's resource as Terraform writes
    /// it. Null where its values were not kept.
    /// </summary>
    internal static string? Held(IUnchangedResourceFields resource) =>
        resource.Values is null
            ? null
            : resource.Kubernetes is not null
                ? YamlText.Document(resource.Values)
                : TerraformText.Block(
            [
                .. TerraformText.Members(resource.Values),
                .. resource.Sensitive.Select(name => KeyValuePair.Create(name, TerraformText.SensitiveValue))
            ]);
}
