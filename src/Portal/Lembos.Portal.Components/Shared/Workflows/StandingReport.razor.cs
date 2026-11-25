using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class StandingReport : ComponentBase
{
    /// <summary>
    /// Each resource or object that the deployment's work recorded as existing, with what the deployment did to it.
    /// </summary>
    [Parameter, EditorRequired] public IReadOnlyList<IStandingResourceFields> Resources { get; set; } = [];

    /// <summary>How many more exist than <see cref="Resources"/> names.</summary>
    [Parameter] public int Omitted { get; set; }

    /// <summary>
    /// Whether a chart's release is deployed here, whose items are called objects. Otherwise this is a module's state.
    /// </summary>
    [Parameter] public bool Chart { get; set; }

    /// <summary>
    /// What the deployment created, updated or replaced comes first, then the rest, each in address order. A reader
    /// comes to see what the deployment changed.
    /// </summary>
    internal IReadOnlyList<IStandingResourceFields> Rows { get; private set; } = [];

    protected override void OnParametersSet() =>
        Rows =
        [
            .. Resources
                .OrderBy(resource => resource.Action is null)
                .ThenBy(resource => resource.Address, StringComparer.Ordinal)
        ];

    /// <summary>
    /// How much exists, and what the deployment did to it. For example: "The release holds 4 objects. The deployment
    /// created 1 and updated 2."
    /// </summary>
    internal string Summary
    {
        get
        {
            var count = Resources.Count + Omitted;
            var held = (Chart, count) switch
            {
                (true, 0) => "The release holds no objects.",
                (true, 1) => "The release holds 1 object.",
                (true, _) => $"The release holds {count} objects.",
                (false, 0) => "The state holds no resources.",
                (false, 1) => "The state holds 1 resource.",
                _ => $"The state holds {count} resources."
            };

            List<string> done =
            [
                .. Resources
                    .Where(resource => resource.Action is not null)
                    .GroupBy(resource => resource.Action!.Value)
                    .OrderBy(group => group.Key)
                    .Select(group => $"{Done(group.Key)} {group.Count()}")
            ];

            return count == 0
                ? held
                : done.Count == 0
                    ? $"{held} The deployment changed none of them."
                    : $"{held} The deployment {Joined(done)}.";
        }
    }

    /// <summary>What a deployment did to one resource, as one word: "created", "updated", "replaced".</summary>
    internal static string Done(ChangeAction action) => action switch
    {
        ChangeAction.Create => "created",
        ChangeAction.Update => "updated",
        ChangeAction.Delete => "deleted",
        ChangeAction.Import => "imported",
        _ => "replaced"
    };

    /// <summary>
    /// What a resource holds. A chart's object is shown as YAML, and a module's resource as Terraform writes it. A
    /// sensitive value is shown as "(sensitive value)". Null where its values were not kept.
    /// </summary>
    internal static string? Held(IStandingResourceFields resource) =>
        resource.Values is null
            ? null
            : resource.Kubernetes is not null
                ? YamlText.Document(resource.Values)
                : TerraformText.Block(
            [
                .. TerraformText.Members(resource.Values),
                .. resource.Sensitive.Select(name => KeyValuePair.Create(name, TerraformText.SensitiveValue))
            ]);

    private static string Joined(IReadOnlyList<string> parts) =>
        parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";
}
