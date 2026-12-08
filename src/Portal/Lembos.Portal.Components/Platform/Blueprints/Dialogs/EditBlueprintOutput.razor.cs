using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class EditBlueprintOutput : BlueprintRowSheet
{
    /// <summary>
    /// The name of the open output at <see cref="BlueprintRowSheet.Level"/>. It is null when an output is being added.
    /// </summary>
    [Parameter] public string? OutputName { get; set; }

    [Parameter] public string Tool { get; set; } = Tools.Terraform;

    [Parameter] public bool IsEnvironment { get; set; }

    /// <summary>How the level compares with its tool: which parts of the output are changed in the tool.</summary>
    [Parameter] public ToolComparisonView? Compared { get; set; }

    private Orchestrator.GraphQL.Client.IToolOutputComparisonFields? Declared =>
        OutputName is { } name ? Compared?.DeclaredOutput(name) : null;

    private OutputDraft? _draft;

    private bool IsHelm => string.Equals(Tool, Tools.Helm, StringComparison.OrdinalIgnoreCase);

    protected override Task OnReadAsync()
    {
        if (OutputName is { } name)
        {
            if ((Version is null ? [] : LevelContract.OutputsAt(Version, Level)).FirstOrDefault(output => output.Name == name) is { } output)
                _draft = OutputDraft.From(output);
            else
                Refusal = "This draft no longer has that output.";
        }
        else
        {
            // A new Helm output starts as the one shape Helm can use; a Terraform one as the only one it may.
            _draft = new OutputDraft { Source = IsHelm ? OutputDraft.Reference : OutputDraft.Own };
        }

        return Task.CompletedTask;
    }

    private Task SaveOutput()
    {
        if (_draft is not { } draft)
            return Task.CompletedTask;

        return Act(async () => draft.OpenedAs is { } openedAs
            ? MutationOutcome.From(await Orchestrator.UpdateOutputDefinition.ExecuteAsync(new Orchestrator.GraphQL.Client.UpdateOutputDefinitionInput
            {
                Id = BlueprintId,
                VersionId = VersionId,
                Level = Level,
                OutputName = openedAs,
                Name = draft.Name.Trim(),
                TypeSchema = draft.Type.ToSchema(),
                Description = Trimmed(draft.Description),
                Source = draft.ToInput()
            }), data => data.UpdateOutputDefinition)
            : MutationOutcome.From(await Orchestrator.AddOutputDefinition.ExecuteAsync(new Orchestrator.GraphQL.Client.AddOutputDefinitionInput
            {
                Id = BlueprintId,
                VersionId = VersionId,
                Level = Level,
                Name = draft.Name.Trim(),
                TypeSchema = draft.Type.ToSchema(),
                Description = Trimmed(draft.Description),
                Source = draft.ToInput()
            }), data => data.AddOutputDefinition));
    }

    private Task RemoveOutput() =>
        ConfirmRemove($"Remove output {_draft?.Name}?",
            "What reads it stops resolving, unless an output fallback answers the name.",
            async () => MutationOutcome.From(await Orchestrator.RemoveOutputDefinition.ExecuteAsync(
                new Orchestrator.GraphQL.Client.RemoveOutputDefinitionInput
                {
                    Id = BlueprintId,
                    VersionId = VersionId,
                    Level = Level,
                    OutputName = OutputName!
                }), data => data.RemoveOutputDefinition));
}
