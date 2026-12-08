using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Delivery;
using Lembos.Portal.Components.Workspace.Specs.Dialogs;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Workspace.Specs;

/// <summary>An act on a spec or one of its versions, named by the dialog key the page opens for it.</summary>
/// <param name="Version">The version it is about; null for an act on the spec.</param>
public sealed record SpecAct(string Key, ISpecVersionFields? Version = null);

/// <summary>The dialog keys of a spec's Versions tab — the same on a component's page and a resource's.</summary>
public static class SpecActs
{
    public const string DeclareSpec = "declare-spec";
    public const string NewVersion = "new-version";
    public const string RenameDraft = "rename-draft";
    public const string DiscardDraft = "discard-draft";
    public const string Publish = "publish-version";
    public const string Deprecate = "deprecate-version";
    public const string Withdraw = "withdraw-version";
    public const string Notes = "draft-notes";
    public const string BuiltAgainst = "built-against";
    public const string Retention = "retention";

    // A row's own sheet, opened by the tab: `for` names the row — an environment's id, or an input's name.
    public const string Placement = "spec-placement";
    public const string Stage = "spec-stage";
    public const string Input = "spec-input";
    public const string Layer = "spec-layer";

    // What an entry gate on a version's path asks; `for` names its environment's id. Opened on any version.
    public const string Gate = "spec-gate";

    /// <summary>The `for` of a placement not made yet.</summary>
    public const string NewPlacement = "new";
}

public partial class SpecVersionsTab : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    /// <summary>The component or resource the spec is for — how its authoring data and sheets reach it.</summary>
    [Parameter, EditorRequired] public Guid SubjectId { get; set; }

    /// <summary>Told when a row's sheet saved something, so the page reads the version again.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    [Parameter] public bool Busy { get; set; }

    /// <summary>Why the spec could not be read — scoped to the tab rather than to the page.</summary>
    [Parameter] public string? Error { get; set; }

    /// <summary>Whether a spec is declared at all; a subject without one has nowhere to put a version.</summary>
    [Parameter] public bool HasSpec { get; set; }

    [Parameter] public bool IsResource { get; set; }

    /// <summary>The version in view, or null when there is none.</summary>
    [Parameter] public ISpecVersionFields? Selected { get; set; }

    /// <summary>The version in force. A version that is not in force is compared with it.</summary>
    [Parameter] public ISpecVersionFields? InForce { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<SwitchOption<string>> Options { get; set; } = [];

    [Parameter] public EventCallback<string> SelectedChanged { get; set; }

    /// <summary>Whether a version is open beside the list, rather than the table of every version.</summary>
    [Parameter] public bool VersionOpen { get; set; }

    [Parameter] public EventCallback OnVersionClosed { get; set; }

    /// <summary>The permission that writing a version requires.</summary>
    [Parameter, EditorRequired] public string WritePermission { get; set; } = string.Empty;

    /// <summary>The permission that deprecating, withdrawing and discarding require.</summary>
    [Parameter, EditorRequired] public string ArchivePermission { get; set; } = string.Empty;

    /// <summary>The blueprint the subject is written against, for the Built against card's link.</summary>
    [Parameter] public Guid? BlueprintId { get; set; }

    [Parameter] public string? BlueprintName { get; set; }


    /// <summary>A blueprint version's tag, by id; null where the page cannot name it.</summary>
    [Parameter, EditorRequired] public Func<Guid, string?> BlueprintVersionTag { get; set; } = _ => null;

    [Parameter, EditorRequired] public Func<Guid, string?> EnvironmentName { get; set; } = _ => null;

    /// <summary>Where a version is read, by tag — the link the not-in-force notice gives.</summary>
    [Parameter] public Func<string, string>? VersionHref { get; set; }

    /// <summary>An act the page opens a dialog for.</summary>
    [Parameter] public EventCallback<SpecAct> OnAct { get; set; }

    /// <summary>
    /// What a release is asked now at each environment's entry gate, which the path marks and opens (ADR015).
    /// </summary>
    [Parameter] public IReadOnlyList<IEntryGateFields> EntryGates { get; set; } = [];

    private static bool IsDraft(ISpecVersionFields version) => version.Status == VersionStatus.Draft;

    private string Subject => IsResource ? "resource" : "component";

    private Task Act(string key, ISpecVersionFields? version = null) => OnAct.InvokeAsync(new SpecAct(key, version));

    // ── What the cards are read against ──
    //
    // The blueprint's versions, the environments and their slots, the stage vocabulary: read once for the subject, so
    // the inputs read as their blueprint declares them and the path is drawn from the version on view.

    private Guid? _loadedFor;
    private ISpecAuthoringBlueprint? _blueprint;
    private Guid _specId;
    private IReadOnlyList<DesignStage> _stages = [];
    private IReadOnlyList<DesignEnvironment> _environments = [];

    /// <summary>
    /// The names of the component's dependencies, by id, because a reference stores only the id. Empty for a resource.
    /// </summary>
    private IReadOnlyDictionary<Guid, string> _targetNames = new Dictionary<Guid, string>();

    /// <summary>Why the authoring data could not be read; the cards then show what the version alone says.</summary>
    private string? _authoringProblem;

    private (Guid Id, string? Hash)? _drawnFor;
    private SpecDeliveryView? _delivery;

    /// <summary>Why drawing the path again was refused, in the server's words.</summary>
    private string? _refusal;

    private bool _busy;

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor != SubjectId && SubjectId != Guid.Empty)
        {
            _loadedFor = SubjectId;
            var result = await Orchestrator.GetSpecAuthoring.ExecuteAsync(SubjectId, IsResource, ComponentCancellationToken);

            if (result.IsErrorResult())
            {
                _authoringProblem = result.Errors[0].Message;
            }
            else
            {
                var data = result.Data!;
                _authoringProblem = null;
                _blueprint = IsResource ? data.Resource?.Blueprint : data.Component?.Blueprint;
                _specId = (IsResource ? data.ResourceSpec?.Id : data.ComponentSpec?.Id) ?? Guid.Empty;
                _stages = SpecDeliveryView.Stages(data.Stages);
                _environments = SpecDeliveryView.Environments(data.EnvironmentsConnection?.Nodes ?? [], _stages);
                _targetNames = (data.Targets ?? []).DistinctBy(target => target.TargetId)
                    .ToDictionary(target => target.TargetId, target => target.QualifiedName);
            }

            _drawnFor = null;
        }

        // Drawn again whenever the version on view changes — another one picked, or this one saved.
        if (Selected is { } version && _drawnFor != (version.Id, version.ContentHash) && _environments.Count > 0)
        {
            _drawnFor = (version.Id, version.ContentHash);
            _delivery = SpecDeliveryView.Read(version, _environments, _stages);
        }

        await LoadValuesAsync();

        // Asked on every pass, not only the first: the versions arrive after the tab mounts, and a sheet named in
        // the address waits for the draft it edits.
        await OpenDialogFromUrlAsync();
    }

    /// <summary>
    /// Where each value a layer reads comes from. Below Common, the sources follow how the server layered the values:
    /// each value is named where it is after a merge, with its layer. So a templated part of a merged item is found at
    /// the item where it is now. Common shows only what it writes itself.
    /// </summary>
    private IReadOnlyDictionary<string, ValueSource> SourcesOf(SpecLayer layer, ISpecVersionFields version)
    {
        if (layer.IsCommon || ValuesOf(layer)?.Values is not { } layered)
            return ValueSource.Of(layer.ValuesIn(version), layer.Above?.Reads(version) ?? [], layer.Above?.Label(EnvironmentName), _targetNames);

        var mine = layer.SlotName is null ? "Environment" : "Slot";
        var above = layered.Where(value => value.Layer != mine).Select(value => (value.Layer, Value: (IInputValueFields)value.Value)).ToList();

        return ValueSource.Of(
            [.. layered.Where(value => value.Layer == mine).Select(value => (IInputValueFields)value.Value)],
            [.. above.Select(pair => pair.Value)],
            name => above.FirstOrDefault(pair => pair.Value.Name == name).Layer is "Environment" && layer.EnvironmentId is { } id
                ? new SpecLayer(id).Label(EnvironmentName)
                : "Common",
            _targetNames);
    }

    /// <summary>
    /// A reference that the resolver could not answer, named by the dependency's name. The reference itself says
    /// <c>from:resource:&lt;id&gt;:endpoint</c>, and a reader cannot act on an id.
    /// </summary>
    private string NamedReference(string unresolved) =>
        unresolved.Split(':') is ["from", _, var id, var output] && Guid.TryParse(id, out var target)
        && _targetNames.TryGetValue(target, out var name)
            ? $"{name} · {output}"
            : unresolved;

    /// <summary>How each input this layer sets lies over the one above, as its row says it.</summary>
    private static IReadOnlyDictionary<string, string> RuleNotes(SpecLayer layer, ISpecVersionFields version) =>
        layer.RulesIn(version).ToDictionary(
            rule => rule.InputName,
            rule => rule.Mode == "Override" ? "overrides above" : rule.Key is { } key ? $"merges on {key}" : "merges with above",
            StringComparer.Ordinal);

    /// <summary>
    /// What Common can be read as without a place to read it in: its values written as they are. A reference or a
    /// template needs an environment to say what it comes to, so it is shown as written instead.
    /// </summary>
    private static IReadOnlyList<IInputValueFields> Literals(IReadOnlyList<IInputValueFields> values) =>
        [.. values.Where(value => value.Expression is ILiteralExpressionFields)];

    /// <summary>
    /// The blueprint version that the version on view runs. Null while it is not read yet, or when it is no longer
    /// listed.
    /// </summary>
    private ISpecBlueprintVersionFields? BuiltAgainstOf(ISpecVersionFields version) =>
        _blueprint?.Versions.FirstOrDefault(candidate => candidate.Id == version.BlueprintVersionId);

    /// <summary>
    /// What a component's or resource's version takes: its one tool's inputs, in the order an author reads them.
    /// </summary>
    internal static IReadOnlyList<IInputDefinitionFields> TakenBy(ISpecBlueprintVersionFields? version) =>
        version?.Tool.Inputs ?? [];

    /// <summary>
    /// The inputs of the version it runs that the spec side may supply: those that name the spec as a provider.
    /// </summary>
    private IReadOnlyList<IInputDefinitionFields> OfferedInputs(ISpecVersionFields version) =>
    [
        .. TakenBy(BuiltAgainstOf(version)).Where(input => input.Providers.Contains("Spec"))
    ];

    /// <summary>
    /// Values a layer holds for inputs that it may not supply. A change of blueprint version left them behind.
    /// </summary>
    private IReadOnlyList<string> StrayInputs(ISpecVersionFields version, SpecLayer layer)
    {
        if (_loadedFor is null)
            return [];

        var offered = OfferedInputs(version).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);

        // The input a value is of: its name up to a member or an item — `ports[0].name` is of `ports`.
        static string RootOf(string name) => name.IndexOfAny(['.', '[']) is var end and >= 0 ? name[..end] : name;

        return [.. layer.ValuesIn(version).Select(value => value.Name).Where(name => !offered.Contains(RootOf(name))).Distinct(StringComparer.Ordinal)];
    }

    // ── Layers ──
    //
    // Common is always there; an environment's or a slot's layer once it is added, which saves it — saying nothing yet,
    // and reading the layers above until it does — and until it is removed.

    private IReadOnlyList<SpecLayer> LayersOf(ISpecVersionFields version) => Ordered(SpecLayer.Of(version));

    private IReadOnlyList<SpecLayer> Ordered(IEnumerable<SpecLayer> layers) =>
    [
        .. layers
            .OrderBy(layer => layer.IsCommon ? 0 : 1)
            .ThenBy(layer => EnvironmentName(layer.EnvironmentId ?? Guid.Empty), StringComparer.OrdinalIgnoreCase)
            .ThenBy(layer => layer.SlotName is null ? 0 : 1)
            .ThenBy(layer => layer.SlotName, StringComparer.Ordinal)
    ];

    // ── A layer opened from the path ──
    //
    // A place on the version's path — an environment's box, a slot's card — opens its input layer here, by the address,
    // rather than a dialog over what it belongs to: the layer is where its values are read and, on a draft, set. On a
    // draft a place with no layer of its own opens Add input layer on that place's layer instead, and the layer saved is then
    // opened here. On a published version such a place opens nothing: it has nothing of its own to show.

    /// <summary>The query parameter naming the layer the path opened: an environment's id, or <c>id/slot</c>.</summary>
    private const string LayerParam = "layer";

    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>The layer the path opened, where it opened one.</summary>
    private SpecLayer? _opened;

    /// <summary>Whether the layer just opened is still to be brought into view, once it is drawn.</summary>
    private bool _bringOpened;

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        var opened = query.Get(LayerParam) is { Length: > 0 } key ? SpecLayer.Parse(key) : null;

        if (opened != _opened)
            (_opened, _bringOpened) = (opened, opened is not null);
    }

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query)
    {
        await LoadValuesAsync();
        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        // Once every layer is drawn with what it reads: brought into view sooner, the panels above it grew as their
        // values arrived and pushed it back out of sight.
        if (_bringOpened && _opened is { } opened && _loadedFor is not null && !_valuesReading
            && Selected is { } version && LayersOf(version).Contains(opened)
            && (opened.IsCommon || _valuesFor is { } read && read.Version == version.Id && read.Layers.Split(',').Contains(opened.Key)))
        {
            _bringOpened = false;
            await Interop.BringIntoViewAsync($"[data-layer='{opened.Key}']");
        }
    }

    /// <summary>
    /// Where a place on the path leads for its inputs, by its layer key: its layer here, or, on a draft, the Add input
    /// layer sheet for it.
    /// </summary>
    private LayerLink? LayerLinkOf(string layerKey)
    {
        if (Selected is not { } version)
            return null;

        var layer = SpecLayer.Parse(layerKey);

        return LayersOf(version).Contains(layer) ? new LayerLink(HrefWith(LayerParam, layer.Key), Adds: false)
            : version.Status == VersionStatus.Draft && AddableLayers(version).Contains(layer)
                ? new LayerLink(DialogHref(SpecActs.Layer, layer.Key), Adds: true)
                : null;
    }

    private IReadOnlyList<SpecLayer> AddableLayers(ISpecVersionFields version) =>
        [.. SpecLayer.Possible(version).Except(LayersOf(version))];

    /// <summary>What a layer's heading shows under its name: what it is laid over.</summary>
    private string LayerCaption(SpecLayer layer) =>
        layer.IsCommon ? "every environment"
        : layer.SlotName is null ? $"over Common{(StageOf(layer.EnvironmentId!.Value) is { } stage ? $" · {stage}" : "")}"
        : $"slot of {new SpecLayer(layer.EnvironmentId).Label(EnvironmentName)}";

    /// <summary>How many inputs a layer sets, for its panel's heading.</summary>
    private static string SetCaption(SpecLayer layer, ISpecVersionFields version)
    {
        var set = layer.ValuesIn(version)
            .Select(value => value.Name.IndexOfAny(['.', '[']) is var end and >= 0 ? value.Name[..end] : value.Name)
            .Distinct(StringComparer.Ordinal)
            .Count();

        return set == 0 ? (layer.IsCommon ? "nothing set" : "nothing set — reads the layers above") : $"{set} set";
    }

    /// <summary>
    /// Adds a layer in its sheet and opens it here. The sheet saves the layer, which says nothing yet. When a place on
    /// the path names the layer, the sheet starts on that place's layer. A layer that the version already has, or
    /// cannot have, opens nothing, as a stale link does.
    /// </summary>
    private async Task OpenLayerSheet()
    {
        if (Selected is not { } version)
            return;

        var asked = DialogSubject is { Length: > 0 } subject && subject != SpecActs.NewPlacement ? SpecLayer.Parse(subject) : null;

        if (asked is not null && !AddableLayers(version).Contains(asked))
            return;

        var parameters = SpecDrafting.Sheet(SubjectId, IsResource, version);
        parameters.Add(nameof(EditSpecLayer.LayerKey), asked?.Key);

        var dialog = await Dialogs.ShowAsync<EditSpecLayer>($"{version.VersionTag} · add input layer", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false, Data: string added })
        {
            // The dialog's outcome: the address leaves the sheet for the layer it added.
            SetQueryParam(LayerParam, added);
            await OnChanged.InvokeAsync();
        }
    }

    /// <summary>
    /// Removes a layer after the author confirms. What it set goes with it, and where it ran reads the layers above.
    /// </summary>
    private async Task RemoveLayerAsync(ISpecVersionFields version, SpecLayer layer)
    {
        var dialog = await Dialogs.ShowAsync<ConfirmDialog>($"Remove the {layer.Label(EnvironmentName)} layer?", new DialogParameters<ConfirmDialog>
        {
            {
                sheet => sheet.Message,
                layer.ValuesIn(version).Count == 0
                    ? "The layer says nothing yet, so nothing it sets is lost."
                    : "Everything this layer sets is cleared, and it reads the layers above it again."
            },
            { sheet => sheet.ConfirmLabel, "Remove" },
            { sheet => sheet.ConfirmColor, Color.Error },
            { sheet => sheet.SuccessMessage, "Layer removed." },
            {
                sheet => sheet.OnConfirm,
                async () => MutationOutcome.From(await Orchestrator.SetInstanceSpecDraftInputs.ExecuteAsync(layer.Without(_specId, version)), data => data.SetInstanceSpecDraftInputs)
            }
        }, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await OnChanged.InvokeAsync();
    }

    // ── What a layer reads ──
    //
    // The server's resolution for every environment and slot layer — every layer above it, the blueprint's answers and
    // defaults — so what a layer reads is what a placement there would be given, never a guess made here. Read together
    // for the version on view, since every layer is drawn at once.

    private IReadOnlyDictionary<string, IGetSpecVersionValues_InstanceSpecVersionValues> _values =
        new Dictionary<string, IGetSpecVersionValues_InstanceSpecVersionValues>();

    private (Guid Version, string? Hash, string Layers)? _valuesFor;

    /// <summary>
    /// Whether the layers' values are being read, so what is drawn does not have its full height yet.
    /// </summary>
    private bool _valuesReading;

    private IGetSpecVersionValues_InstanceSpecVersionValues? ValuesOf(SpecLayer layer) => _values.GetValueOrDefault(layer.Key);

    private async Task LoadValuesAsync()
    {
        if (Selected is not { } version || _specId == Guid.Empty)
        {
            (_values, _valuesFor) = (new Dictionary<string, IGetSpecVersionValues_InstanceSpecVersionValues>(), null);
            return;
        }

        var layers = LayersOf(version).Where(layer => !layer.IsCommon).ToList();
        var key = (version.Id, version.ContentHash, string.Join(",", layers.Select(layer => layer.Key)));

        if (_valuesFor == key)
            return;

        _valuesFor = key;
        _valuesReading = true;

        (string Key, IGetSpecVersionValues_InstanceSpecVersionValues? Values)[] read;

        try
        {
            read = await Task.WhenAll(layers.Select(async layer =>
            {
                var result = await Orchestrator.GetSpecVersionValues.ExecuteAsync(
                    _specId, version.Id, layer.EnvironmentId!.Value, layer.SlotName, ComponentCancellationToken);

                return (layer.Key, Values: result.IsErrorResult() ? null : result.Data?.InstanceSpecVersionValues);
            }));
        }
        finally
        {
            _valuesReading = false;
        }

        if (_valuesFor == key)
        {
            _values = read.Where(entry => entry.Values is not null)
                .ToDictionary(entry => entry.Key, entry => entry.Values!, StringComparer.Ordinal);
        }
    }

    // Built here rather than written as lambdas in the templates: a template in @code is compiled before the components
    // it hands them to are known, and a lambda handed to one has no type to become.

    private EventCallback RemoveLayerCallback(ISpecVersionFields version, SpecLayer layer) =>
        EventCallback.Factory.Create(this, () => RemoveLayerAsync(version, layer));

    private EventCallback OpenLayerAdd => EventCallback.Factory.Create(this, () => OpenRow(SpecActs.Layer, SpecActs.NewPlacement));

    private EventCallback OpenInputFor(SpecLayer layer, string name) =>
        EventCallback.Factory.Create(this, () => OpenRow(SpecActs.Input, InputSubject(layer, name)));

    /// <summary>An input's sheet names the layer and the input: <c>layer|name</c>.</summary>
    private static string InputSubject(SpecLayer layer, string name) => $"{layer.Key}|{name}";

    private static string? SideSchemaOf(IInputDefinitionFields input) =>
        SideSchema.For(input.CheckedTypeSchema, [.. input.Bindings.Select(binding => (binding.Path, binding.Provider))], "Spec");

    private string? StageOf(Guid environmentId) =>
        _environments.FirstOrDefault(environment => environment.Id == environmentId) is { } environment
            ? environment.Stage : null;

    /// <summary>Whether an environment is left to place the version in.</summary>
    private bool CanAddPlacement(ISpecVersionFields version) =>
        _environments.Any(environment => (version.Intent ?? []).All(entry => entry.EnvironmentId != environment.Id));

    // ── A row's own sheet ──

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            [SpecActs.Placement] = new(WritePermission, OpenPlacement),
            [SpecActs.Stage] = new(WritePermission, OpenStage),
            [SpecActs.Input] = new(WritePermission, OpenInput),
            [SpecActs.Layer] = new(WritePermission, OpenLayerSheet),
            // The permission the gates are read under, for a component's spec and a resource's alike.
            [SpecActs.Gate] = new(PermissionNames.CatalogComponentsRead, OpenGate)
        };

    /// <summary>
    /// A sheet edits a draft, once what it chooses from has arrived. What a gate asks only reads, so it opens on any
    /// version.
    /// </summary>
    protected override bool DialogsReady =>
        _loadedFor is not null && (Selected is { Status: VersionStatus.Draft } || (OpenDialog == SpecActs.Gate && Selected is not null));

    /// <summary>The sheet an entry gate opens, by its environment's id.</summary>
    private string GateLinkOf(Guid environmentId) => DialogHref(SpecActs.Gate, environmentId.ToString());

    private async Task OpenGate()
    {
        if (DialogSubject is not { } subject || !Guid.TryParse(subject, out var id)
            || EntryGates.FirstOrDefault(gate => gate.EnvironmentId == id) is not { AsksAnything: true } gate
            || Selected?.Intent?.Any(entry => entry.EnvironmentId == id) != true)
        {
            return;
        }

        var parameters = new DialogParameters<SpecEntryGate>
        {
            { sheet => sheet.Gate, gate },
            { sheet => sheet.EnvironmentName, EnvironmentLabel(id) },
            { sheet => sheet.IsResource, IsResource }
        };

        var dialog = await Dialogs.ShowAsync<SpecEntryGate>($"Into {EnvironmentLabel(id)}", parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        await dialog.Result;
    }

    private void OpenRow(string key, string subject) => OpenDialogByKey(key, subject);

    private Task OpenPlacement() =>
        DialogSubject == SpecActs.NewPlacement ? ShowSheet<EditSpecPlacement>("add an environment", null) : Task.CompletedTask;

    private Task OpenStage() =>
        DialogSubject is { } subject && Guid.TryParse(subject, out var id) && Selected?.Intent?.Any(entry => entry.EnvironmentId == id) == true
            ? ShowSheet<EditSpecStage>($"{EnvironmentLabel(id)} stage", new Dictionary<string, object?> { { nameof(EditSpecStage.EnvironmentId), id } })
            : Task.CompletedTask;

    private Task OpenInput()
    {
        if (DialogSubject?.Split('|', 2) is not [var layerKey, { Length: > 0 } name])
            return Task.CompletedTask;

        var layer = SpecLayer.Parse(layerKey);

        return ShowSheet<EditSpecInput>(
            layer.IsCommon ? name : $"{name} · {layer.Label(EnvironmentName)}",
            new Dictionary<string, object?> { { nameof(EditSpecInput.InputName), name }, { nameof(EditSpecInput.LayerKey), layer.Key } },
            MaxWidth.Medium);
    }

    private string EnvironmentLabel(Guid id) => EnvironmentName(id) ?? "an environment";

    private async Task ShowSheet<TSheet>(string title, Dictionary<string, object?>? extra, MaxWidth width = MaxWidth.Small)
        where TSheet : IComponent
    {
        if (Selected is not { } version)
            return;

        var parameters = SpecDrafting.Sheet(SubjectId, IsResource, version);

        foreach (var (key, value) in extra ?? [])
            parameters.Add(key, value);

        var dialog = await Dialogs.ShowAsync<TSheet>($"{version.VersionTag} · {title}", parameters,
            new DialogOptions { MaxWidth = width, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await OnChanged.InvokeAsync();
    }

    /// <summary>
    /// Takes an environment the draft places in out of it, and out of its path, which is joined around the stage left
    /// out. Saved at once, as every other change to a draft is. The draft's readiness offers it for an environment where
    /// nothing is built yet (finding 57 of the AKS install test of 1.0.0).
    /// </summary>
    private async Task LeaveOutAsync(ISpecVersionFields version, Guid environmentId)
    {
        if (_loadedFor is null)
            return;

        if (SpecDeliveryView.Read(version, _environments, _stages) is not { Design: { } design })
        {
            _refusal = "This version's release path cannot be drawn here, so an environment cannot be left out of it from this page.";
            return;
        }

        _busy = true;
        _refusal = null;

        try
        {
            design.Remove(environmentId);

            var authoring = await Orchestrator.GetSpecAuthoring.ExecuteAsync(SubjectId, IsResource, ComponentCancellationToken);
            var specId = (IsResource ? authoring.Data?.ResourceSpec?.Id : authoring.Data?.ComponentSpec?.Id) ?? Guid.Empty;

            var outcome = MutationOutcome.From(await Orchestrator.SetInstanceSpecDraftDelivery.ExecuteAsync(
                SpecDeliveryView.Input(specId, version.Id, design)), data => data.SetInstanceSpecDraftDelivery);

            if (outcome.Succeeded)
                await OnChanged.InvokeAsync();
            else
                _refusal = outcome.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Draws the path again from where the version is placed, over a graph that the stages cannot draw. This is the
    /// author's choice, and the page never does it for them. It is saved at once, as every other change to a draft is.
    /// </summary>
    private async Task RedrawAsync(ISpecVersionFields version)
    {
        if (_loadedFor is null)
            return;

        _busy = true;
        _refusal = null;

        try
        {
            var authoring = await Orchestrator.GetSpecAuthoring.ExecuteAsync(SubjectId, IsResource, ComponentCancellationToken);
            var specId = (IsResource ? authoring.Data?.ResourceSpec?.Id : authoring.Data?.ComponentSpec?.Id) ?? Guid.Empty;

            var outcome = MutationOutcome.From(await Orchestrator.SetInstanceSpecDraftDelivery.ExecuteAsync(
                SpecDeliveryView.Input(specId, version.Id, SpecDeliveryView.Redraw(version, _environments, _stages))), data => data.SetInstanceSpecDraftDelivery);

            if (outcome.Succeeded)
                await OnChanged.InvokeAsync();
            else
                _refusal = outcome.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private EventCallback<DesignBox> EditStageOf(ISpecVersionFields version) =>
        IsDraft(version)
            ? EventCallback.Factory.Create<DesignBox>(this, box => OpenRow(SpecActs.Stage, box.EnvironmentId.ToString()))
            : default;
}
