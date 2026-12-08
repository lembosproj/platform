using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Workspace.Specs.Dialogs;

/// <summary>
/// What every sheet of a spec draft does the same way. It reads the draft and what it chooses from in one document. It
/// sends one command per act and reads again after it, so what is on screen is what the server stored, and a refusal
/// is shown in the server's words. When it closes, it tells the page whether anything changed. The sheets differ only
/// in their fields.
/// </summary>
public abstract class SpecDraftSheet : ComponentBase
{
    [Inject] protected IOrchestratorClient Orchestrator { get; set; } = null!;

    [CascadingParameter] protected IMudDialogInstance Dialog { get; set; } = null!;

    /// <summary>
    /// The component or resource the spec is for. A spec is reached through it, because a spec has no name of its own.
    /// </summary>
    [Parameter, EditorRequired] public Guid SubjectId { get; set; }

    [Parameter] public bool IsResource { get; set; }

    [Parameter, EditorRequired] public Guid VersionId { get; set; }

    protected Guid SpecId { get; private set; }

    /// <summary>The component's or resource's name, which the sheets use to say what they are about.</summary>
    protected string? SubjectName { get; private set; }

    /// <summary>
    /// The spec's version as this sheet last read it, which its commands expect (ADR008).
    /// </summary>
    /// <remarks>
    /// The sheet's own read rather than the page's: the page notes the component's or resource's version, and the spec
    /// is another aggregate. The sheet reads it again after each of its own saves, so a sheet that saves row by row is
    /// not refused for its own change. The cost is that a change someone else makes between the save and the new read
    /// is not caught.
    /// </remarks>
    protected long? SpecVersion { get; private set; }

    /// <summary>The draft as last read.</summary>
    protected ISpecVersionFields? Version { get; private set; }

    /// <summary>The blueprint the subject is written against; null where the reader may not read it.</summary>
    protected ISpecAuthoringBlueprint? Blueprint { get; private set; }

    protected IReadOnlyList<IGetSpecAuthoring_EnvironmentsConnection_Nodes> Environments { get; private set; } = [];

    protected IReadOnlyList<IGetSpecAuthoring_Stages> Stages { get; private set; } = [];

    /// <summary>What a value may be read from; none for a resource.</summary>
    protected IReadOnlyList<IGetSpecAuthoring_Targets> Targets { get; private set; } = [];

    protected bool Loaded { get; private set; }

    protected bool Busy { get; private set; }

    /// <summary>Why the last command was refused, in the server's words.</summary>
    protected string? Refusal { get; set; }

    /// <summary>
    /// Why the draft could not be read: the server's message, or that the draft is gone. The sheet shows it with a
    /// retry in place of its fields, never as an empty form (ADR017).
    /// </summary>
    protected string? ReadProblem { get; private set; }

    private bool _changed;

    protected override Task OnInitializedAsync() => ReloadAsync();

    protected async Task ReloadAsync()
    {
        ReadProblem = null;
        var result = await Orchestrator.GetSpecAuthoring.ExecuteAsync(SubjectId, IsResource);

        if (result.IsErrorResult())
        {
            ReadProblem = result.Errors[0].Message;
            return;
        }

        var data = result.Data!;
        var versions = IsResource
            ? (IReadOnlyList<ISpecVersionFields>?)data.ResourceSpec?.Versions
            : data.ComponentSpec?.Versions;

        SpecId = (IsResource ? data.ResourceSpec?.Id : data.ComponentSpec?.Id) ?? Guid.Empty;
        SpecVersion = IsResource ? data.ResourceSpec?.Audit.ConcurrencyToken : data.ComponentSpec?.Audit.ConcurrencyToken;
        Version = versions?.FirstOrDefault(version => version.Id == VersionId);

        if (Version is not { Status: VersionStatus.Draft })
        {
            ReadProblem = "This draft is no longer here — it was published or discarded meanwhile.";
            return;
        }

        Blueprint = IsResource ? data.Resource?.Blueprint : data.Component?.Blueprint;
        SubjectName = IsResource ? data.Resource?.QualifiedName : data.Component?.QualifiedName;
        Environments = data.EnvironmentsConnection?.Nodes ?? [];
        Stages = data.Stages;
        Targets = data.Targets ?? [];

        if (!Loaded)
            OnFirstRead(Version);

        Loaded = true;
    }

    /// <summary>
    /// Fills a sheet's fields from the draft as first read. A later read leaves alone what the author is editing.
    /// </summary>
    protected virtual void OnFirstRead(ISpecVersionFields version) { }

    /// <summary>
    /// The blueprint version the draft is built against, as the sheets read it. Null when it is not listed.
    /// </summary>
    protected ISpecBlueprintVersionFields? BuiltAgainst =>
        Version is { } version
            ? Blueprint?.Versions.FirstOrDefault(candidate => candidate.Id == version.BlueprintVersionId)
            : null;

    protected string? EnvironmentName(Guid environmentId) =>
        Environments.FirstOrDefault(environment => environment.Id == environmentId)?.QualifiedName;

    protected IReadOnlyList<DesignStage> DesignStages => SpecDeliveryView.Stages(Stages);

    protected IReadOnlyList<DesignEnvironment> DesignEnvironments => SpecDeliveryView.Environments(Environments, DesignStages);

    /// <summary>
    /// The draft's placement and path, read fresh on each call. A sheet edits its own copy and saves the whole section.
    /// </summary>
    protected SpecDeliveryView ReadDelivery() =>
        Version is { } version ? SpecDeliveryView.Read(version, DesignEnvironments, DesignStages) : new SpecDeliveryView(null, null);

    /// <summary>
    /// Saves the placement and path as <paramref name="design"/> has them, and closes once the server accepts them.
    /// </summary>
    protected Task SaveDelivery(DeliveryDesign design) =>
        Save(async () =>
        {
            var input = SpecDeliveryView.Input(SpecId, VersionId, design);
            input.ExpectedConcurrencyToken = SpecVersion;
            return MutationOutcome.From(await Orchestrator.SetInstanceSpecDraftDelivery.ExecuteAsync(input), data => data.SetInstanceSpecDraftDelivery);
        });

    /// <summary>One command, then the draft as the server now holds it.</summary>
    protected async Task<bool> Act(Func<Task<MutationOutcome>> command)
    {
        Busy = true;
        Refusal = null;

        try
        {
            var outcome = await command();

            if (!outcome.Succeeded)
            {
                Refusal = outcome.Message;
                return false;
            }

            _changed = true;
            await ReloadAsync();
            return true;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// For a sheet that saves its whole section: one command, then the sheet closes once the server accepts it.
    /// </summary>
    protected async Task Save(Func<Task<MutationOutcome>> command)
    {
        if (await Act(command))
            Done();
    }

    protected void Done()
    {
        if (_changed)
            Dialog.Close(DialogResult.Ok(true));
        else
            Dialog.Cancel();
    }

    protected void Cancel() => Done();
}
