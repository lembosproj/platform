using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class EditDriftIgnore : BlueprintRowSheet
{
    /// <summary>
    /// One rule as a draft's list shows it, for either tool: a chart's kind or a module's resource type, one object or
    /// resource of that kind or type, and what is left out of it.
    /// </summary>
    /// <param name="Of">A chart's kind of object, or a module's resource type.</param>
    /// <param name="Name">
    /// One object by name, or one resource by address. When it is null, the rule covers every object or resource of
    /// that kind or type.
    /// </param>
    /// <param name="Paths">
    /// A chart's fields as JSON pointers, or a module's attributes as <c>ignore_changes</c> names them.
    /// </param>
    public sealed record Rule(string Of, string? Name, IReadOnlyList<string> Paths);

    /// <summary>The draft's tool. It decides the words that the sheet uses and the list that a save sends.</summary>
    [Parameter, EditorRequired] public BlueprintToolType Tool { get; set; }

    /// <summary>
    /// Every rule of what the draft's drift check leaves out now. A save sends this list, with the open rule in it.
    /// </summary>
    [Parameter, EditorRequired] public IReadOnlyList<Rule> Ignores { get; set; } = [];

    /// <summary>The key of the open rule, from <see cref="KeyOf"/>. It is null for a new rule.</summary>
    [Parameter] public string? Opened { get; set; }

    private string? _of;
    private string? _name;
    private string? _paths;

    /// <summary>
    /// A draft's rules, as its tool keeps them. It is null for a tool without rules, or for a level whose drift is not
    /// checked.
    /// </summary>
    public static IReadOnlyList<Rule>? RulesOf(object? tool) => tool switch
    {
        IHelmToolFields chart => [.. chart.DriftIgnores.Cast<IObjectDriftIgnoreFields>().Select(rule => new Rule(rule.Kind, rule.Name, rule.Paths))],
        IModuleToolFields module =>
            [.. module.DriftIgnores.Cast<IResourceDriftIgnoreFields>().Select(rule => new Rule(rule.Type, rule.Address, rule.Attributes))],
        _ => null
    };

    /// <summary>
    /// The key that names a rule in its row and in the URL: <c>Deployment</c>, or <c>Deployment/web</c> for one object.
    /// For a module it is a resource type, or the resource's address, which contains its type.
    /// </summary>
    public static string KeyOf(BlueprintToolType tool, Rule rule) =>
        rule.Name is null ? rule.Of : tool == BlueprintToolType.Helm ? $"{rule.Of}/{rule.Name}" : rule.Name;

    /// <summary>
    /// The sheet's words for a tool's rules: what a rule is about, one of it, every one, and what is left out.
    /// </summary>
    public static (string Of, string One, string Every, string Left) WordsFor(BlueprintToolType tool) =>
        tool == BlueprintToolType.Helm
            ? ("Kind", "Object", "every one", "Fields")
            : ("Resource type", "Resource", "every one", "Attributes");

    protected override void OnParametersSet()
    {
        if (Ignores.FirstOrDefault(rule => KeyOf(Tool, rule) == Opened) is not { } opened)
            return;

        _of = opened.Of;
        _name = opened.Name;
        _paths = string.Join('\n', opened.Paths);
    }

    private bool IsChart => Tool == BlueprintToolType.Helm;

    private bool CanSave => Trimmed(_of) is not null && Paths().Count > 0;

    private List<string> Paths() =>
        [.. (_paths ?? string.Empty).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)];

    private Task Save() =>
        Act(async () => MutationOutcome.From(
            await Send([.. Others(), new Rule(Trimmed(_of)!, Trimmed(_name), Paths())]), data => data.SetBlueprintDraftDriftIgnores));

    private Task Remove() =>
        ConfirmRemove(
            $"Count changes in {Opened} again?",
            IsChart
                ? "Its drift check counts them again, as it counts every field the chart sets."
                : "Its drift check counts them again, as it counts every attribute the module sets.",
            async () => MutationOutcome.From(await Send(Others()), data => data.SetBlueprintDraftDriftIgnores));

    /// <summary>Every rule but the one opened.</summary>
    private List<Rule> Others() => [.. Ignores.Where(rule => KeyOf(Tool, rule) != Opened)];

    private Task<StrawberryShake.IOperationResult<ISetBlueprintDraftDriftIgnoresResult>> Send(List<Rule> rules) =>
        Orchestrator.SetBlueprintDraftDriftIgnores.ExecuteAsync(new SetBlueprintDraftDriftIgnoresInput
        {
            Id = BlueprintId,
            VersionId = VersionId,
            Ignores = IsChart
                ? new DriftIgnoresInput
                {
                    Objects = [.. rules.Select(rule => new ObjectDriftIgnoreInput { Kind = rule.Of, Name = rule.Name, Paths = [.. rule.Paths] })]
                }
                : new DriftIgnoresInput
                {
                    Resources =
                    [
                        .. rules.Select(rule => new ResourceDriftIgnoreInput { Type = rule.Of, Address = rule.Name, Attributes = [.. rule.Paths] })
                    ]
                }
        });
}
