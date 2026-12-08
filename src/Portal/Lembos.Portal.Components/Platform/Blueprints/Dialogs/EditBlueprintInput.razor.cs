using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class EditBlueprintInput : BlueprintRowSheet
{
    /// <summary>
    /// The name of the open input at <see cref="BlueprintRowSheet.Level"/>. It is null when an input is being added.
    /// </summary>
    [Parameter] public string? InputName { get; set; }

    [Parameter, EditorRequired] public string BlueprintType { get; set; } = string.Empty;

    /// <summary>The tool that the level is applied with. The types are offered in that tool's words.</summary>
    [Parameter] public string Tool { get; set; } = Tools.Terraform;

    /// <summary>How the level compares with its tool: which parts of the input are changed in the tool.</summary>
    [Parameter] public ToolComparisonView? Compared { get; set; }

    private IToolInputComparisonFields? Declared => InputName is { } name ? Compared?.DeclaredInput(name) : null;

    private IReadOnlyList<IGetValueVocabulary_ValueVocabulary> _vocabulary = [];
    private InputDraft? _draft;

    protected override async Task OnReadAsync()
    {
        // With the version, environment outputs are offered by name: the contract of what it runs on.
        var vocabulary = await Orchestrator.GetValueVocabulary.ExecuteAsync(BlueprintType, Level, VersionId);
        _vocabulary = vocabulary.Data?.ValueVocabulary ?? [];

        if (InputName is { } name)
        {
            if ((Version is null ? [] : LevelContract.InputsAt(Version, Level)).FirstOrDefault(input => input.Name == name) is { } input)
                _draft = InputDraft.From(input, BlueprintType);
            else
                Refusal = "This draft no longer has that input.";
        }
        else
        {
            _draft = InputDraft.New(BlueprintType);
        }
    }

    private Task SaveInput()
    {
        if (_draft is not { } draft)
            return Task.CompletedTask;

        var bindings = draft.Bindings().ToList();

        return Act(async () => draft.OpenedAs is { } openedAs
            ? MutationOutcome.From(await Orchestrator.UpdateInputDefinition.ExecuteAsync(new UpdateInputDefinitionInput
            {
                Id = BlueprintId,
                VersionId = VersionId,
                Level = Level,
                InputName = openedAs,
                Name = draft.Name.Trim(),
                TypeSchema = draft.Type.ToSchema(),
                Required = draft.Required,
                Description = Trimmed(draft.Description),
                DeclaredDefault = Trimmed(draft.DeclaredDefault),
                Bindings = bindings,
                Limits = draft.LimitInputs(),
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(BlueprintId)
            }), data => data.UpdateInputDefinition)
            : MutationOutcome.From(await Orchestrator.AddInputDefinition.ExecuteAsync(new AddInputDefinitionInput
            {
                Id = BlueprintId,
                VersionId = VersionId,
                Level = Level,
                Name = draft.Name.Trim(),
                TypeSchema = draft.Type.ToSchema(),
                Required = draft.Required,
                Description = Trimmed(draft.Description),
                DeclaredDefault = Trimmed(draft.DeclaredDefault),
                Bindings = bindings,
                Limits = draft.LimitInputs(),
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(BlueprintId)
            }), data => data.AddInputDefinition));
    }

    private Task RemoveInput() =>
        ConfirmRemove($"Remove input {_draft?.Name}?",
            "What a spec or an environment supplies for it is no longer read, and is named as not an input until it is cleared.",
            async () => MutationOutcome.From(await Orchestrator.RemoveInputDefinitions.ExecuteAsync(
                new RemoveInputDefinitionsInput
                {
                    Id = BlueprintId,
                    VersionId = VersionId,
                    Level = Level,
                    InputNames = [InputName!],
                    ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(BlueprintId)
                }), data => data.RemoveInputDefinitions));
}
