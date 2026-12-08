using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class EditEnvironmentTarget : EnvironmentDraftSheet
{
    /// <summary>
    /// The key of the target that is open, such as <c>aws.network</c>. Null for a target being added.
    /// </summary>
    [Parameter] public string? TargetKey { get; set; }

    private IReadOnlyList<IGetEnvironmentTargetChoices_ExecutionTargetsConnection_Nodes> _choices = [];
    private Guid? _targetId;
    private string? _alias;
    private string? _region;
    private bool _prepared;

    private IEnvironmentTargetFields? Stored =>
        TargetKey is { } key ? Version?.Targets.FirstOrDefault(target => target.Key == key) : null;

    /// <summary>
    /// Registered targets only. A target that an environment's blueprint generated is reached through its slot.
    /// </summary>
    private IEnumerable<IGetEnvironmentTargetChoices_ExecutionTargetsConnection_Nodes> Choices =>
        _choices.Where(target => !target.IsGenerated());

    private IGetEnvironmentTargetChoices_ExecutionTargetsConnection_Nodes? Chosen =>
        _choices.FirstOrDefault(target => target.Id == _targetId);

    protected override async Task OnReadAsync(IGetEnvironment_Environment_Versions version)
    {
        if (_choices.Count == 0)
        {
            var choices = await Orchestrator.GetEnvironmentTargetChoices.ExecuteAsync();

            if (choices.IsErrorResult())
                Refusal = choices.Errors[0].Message;
            else
                _choices = choices.Data?.ExecutionTargetsConnection?.Nodes ?? [];
        }

        if (_prepared)
            return;

        _prepared = true;

        if (Stored is { } stored)
            (_targetId, _alias, _region) = (stored.TargetId, stored.Alias, stored.Region);
    }

    private async Task SaveTarget()
    {
        await Act(async () => MutationOutcome.From(await Orchestrator.SetEnvironmentDraftTarget.ExecuteAsync(
            new SetEnvironmentDraftTargetInput
            {
                Id = EnvironmentId,
                VersionId = VersionId,
                Replacing = TargetKey,
                Target = new TargetEntryInput
                {
                    TargetId = _targetId!.Value,
                    Alias = string.IsNullOrWhiteSpace(_alias) ? null : _alias.Trim(),
                    // A region is its provider's: one left from a target that took it is not sent for one that does not.
                    Region = Chosen is { TakesRegion: true } && !string.IsNullOrWhiteSpace(_region) ? _region.Trim() : null
                },
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
            }), data => data.SetEnvironmentDraftTarget));

        if (Refusal is null)
            Dialog.Close(DialogResult.Ok(true));
    }

    /// <summary>
    /// Always asks for confirmation first, because once the target is removed, a module that needs this key has nothing
    /// to configure it from.
    /// </summary>
    private async Task RemoveTarget()
    {
        var confirm = await Dialogs.ShowAsync<ConfirmDialog>($"Stop naming {TargetKey}?", new DialogParameters<ConfirmDialog>
        {
            {
                sheet => sheet.Message,
                "A module that needs it would have nothing to configure it from, which publishing refuses. A slot already built through it stays bound to it."
            },
            { sheet => sheet.ConfirmLabel, "Remove" },
            { sheet => sheet.ConfirmColor, Color.Error },
            {
                sheet => sheet.OnConfirm, async () => MutationOutcome.From(
                    await Orchestrator.RemoveEnvironmentDraftTarget.ExecuteAsync(
                        new RemoveEnvironmentDraftTargetInput
                        {
                            Id = EnvironmentId,
                            VersionId = VersionId,
                            Key = TargetKey!,
                            ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
                        }), data => data.RemoveEnvironmentDraftTarget)
            }
        });

        if (await confirm.Result is { Canceled: false })
            Dialog.Close(DialogResult.Ok(true));
    }
}
