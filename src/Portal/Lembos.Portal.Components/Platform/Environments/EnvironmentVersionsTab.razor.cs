using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Versions;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments;

/// <summary>
/// The sections of an environment version that a draft edits. Each section has its own sheet (ADR017).
/// </summary>
public static class EnvironmentVersionSections
{
    public const string Rename = "rename-draft";
    public const string Discard = "discard-draft";
    public const string Notes = "draft-notes";
    public const string BlueprintVersion = "edit-blueprint-version";
    public const string Hosting = "edit-hosting";
    /// <summary>One input of the version, by "<c>tag|input</c>".</summary>
    public const string Input = "edit-input";
    /// <summary>One declared output of the version, by "<c>tag|output</c>".</summary>
    public const string Output = "edit-output";
    /// <summary>One slot, by "<c>tag|slot</c>".</summary>
    public const string Slot = "edit-slot";

    /// <summary>The order in which a release reaches the slots, edited for every slot at once.</summary>
    public const string SlotOrder = "edit-slot-order";

    /// <summary>A slot to add, by the version's tag.</summary>
    public const string AddSlot = "add-slot";
    /// <summary>One target the version names, by "<c>tag|key</c>", for example <c>1.2.0|aws.network</c>.</summary>
    public const string Target = "edit-target";
    /// <summary>A target to add to the version, by the version's tag.</summary>
    public const string AddTarget = "add-target";
    /// <summary>One slot-level input of one slot, by "<c>tag/slot|input</c>".</summary>
    public const string SlotInput = "edit-slot-input";
    /// <summary>One slot's own value for a declared output, by "<c>tag/slot|output</c>".</summary>
    public const string SlotOutput = "edit-slot-output";
}

public partial class EnvironmentVersionsTab : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public IGetEnvironment_Environment Environment { get; set; } = null!;

    /// <summary>The version in view, or null where nothing has been declared yet.</summary>
    [Parameter] public IGetEnvironment_Environment_Versions? Selected { get; set; }

    /// <summary>Every version, as the rail lists them.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<SwitchOption<string>> Options { get; set; } = [];

    [Parameter] public EventCallback<string> SelectedChanged { get; set; }

    /// <summary>Whether a version is open beside the list, rather than the table of every version.</summary>
    [Parameter] public bool VersionOpen { get; set; }

    [Parameter] public EventCallback OnVersionClosed { get; set; }

    /// <summary>
    /// Where a version's own link goes. The page provides it, because the page knows its own address.
    /// </summary>
    [Parameter, EditorRequired] public Func<string, string> VersionHref { get; set; } = null!;

    [Parameter] public EventCallback OnNewVersion { get; set; }

    /// <summary>
    /// Opens one section's sheet for the version in view. The argument is an <see cref="EnvironmentVersionSections"/>
    /// key.
    /// </summary>
    [Parameter] public EventCallback<string> OnEdit { get; set; }

    /// <summary>
    /// An input's own Edit button. It passes the input's slot, or null for an input of the version, and the input.
    /// </summary>
    [Parameter] public EventCallback<(string? Slot, string Input)> OnEditInput { get; set; }

    /// <summary>
    /// An output's own Edit button. It passes the slot whose own value it is, or null for the version's value, and the
    /// output.
    /// </summary>
    [Parameter] public EventCallback<(string? Slot, string Output)> OnEditOutput { get; set; }

    /// <summary>A slot's own Edit button, by the slot's name.</summary>
    [Parameter] public EventCallback<string> OnEditSlot { get; set; }

    /// <summary>Opens one target that the version names, by its key.</summary>
    [Parameter] public EventCallback<string> OnEditTarget { get; set; }

    [Parameter] public EventCallback<IGetEnvironment_Environment_Versions> OnPublish { get; set; }

    [Parameter] public EventCallback<IGetEnvironment_Environment_Versions> OnDeprecate { get; set; }

    [Parameter] public EventCallback<IGetEnvironment_Environment_Versions> OnWithdraw { get; set; }

    private IBlueprintVersionContract? _blueprintVersion;
    private IGetBlueprintVersionContract_BlueprintByVersion? _environmentBlueprint;
    private IEnvironmentLevelValues? _foundation;
    private readonly Dictionary<string, IEnvironmentLevelValues> _slotValues =
        new(StringComparer.Ordinal);

    private bool _loading;
    private string? _problem;

    /// <summary>
    /// What the loaded readings describe: the version and its content. An edit changes the content, so the readings
    /// are read again.
    /// </summary>
    private (Guid Id, string? Hash)? _loadedFor;

    private bool IsDraft => Selected?.Status == VersionStatus.Draft;

    /// <summary>
    /// The state of each section of the draft. The server works it out, and the page only draws it (ADR017).
    /// </summary>
    private IReadOnlyList<IReadinessSectionFields> ReadinessOf => Selected?.Readiness ?? [];

    private string? PublishBlocker => Readiness.Blocker(Selected?.Readiness);

    protected override async Task OnParametersSetAsync()
    {
        if (Selected is not { } version || _loadedFor == (version.Id, version.ContentHash))
            return;

        // Another version starts from nothing. The same one, edited, keeps what is drawn until the new reading lands:
        // cleared first, its cards collapsed for the moment of the read, and a long draft's pane lost its scroll.
        if (_loadedFor?.Id != version.Id)
            Clear();

        _loadedFor = (version.Id, version.ContentHash);
        await LoadAsync(version);
    }

    private void Clear()
    {
        _problem = null;
        _blueprintVersion = null;
        _environmentBlueprint = null;
        _foundation = null;
        _slotValues.Clear();
    }

    /// <summary>
    /// Loads the blueprint version that the version is built from, and what each level resolves to: the foundation
    /// once, and every slot. The inputs cards show these beside what the version supplies.
    /// </summary>
    private async Task LoadAsync(IGetEnvironment_Environment_Versions version)
    {
        _loading = true;

        try
        {
            await ReadAsync(version);
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task ReadAsync(IGetEnvironment_Environment_Versions version)
    {
        var blueprintVersionId = version.BlueprintVersionId;
        var contract = await Orchestrator.GetBlueprintVersionContract.ExecuteAsync(blueprintVersionId);

        if (contract.IsErrorResult())
        {
            Clear();
            _problem = contract.Errors[0].Message;
            return;
        }

        // Every level in one answer, the foundation's and each slot's.
        var resolution = await Orchestrator.GetEnvironmentVersionResolution.ExecuteAsync(Environment.Id, version.Id);

        // Replaced together, once both are read, so the cards change once rather than empty and fill again.
        Clear();
        _environmentBlueprint = contract.Data?.BlueprintByVersion;
        _blueprintVersion = _environmentBlueprint?.Versions.FirstOrDefault(candidate => candidate.Id == blueprintVersionId);

        if (resolution.IsErrorResult())
        {
            _problem = resolution.Errors[0].Message;
            return;
        }

        if (resolution.Data?.EnvironmentVersionResolution is not { } levels)
            return;

        _foundation = levels.Foundation;

        foreach (var slot in levels.Slots)
            _slotValues[slot.SlotName] = slot;
    }

    private void Edit(string section) => OnEdit.InvokeAsync(section);

    private EventCallback EditCallback(string section) => EventCallback.Factory.Create(this, () => Edit(section));

    /// <summary>Whether a slot has an instance.</summary>
    private bool IsRealised(string slot) =>
        Environment.Instances.Any(instance => string.Equals(instance.SlotName, slot, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The line under a slot's name: what the slot depends on, and whether it is built. Null when the slot depends on
    /// nothing and is built.
    /// </summary>
    private static string? SlotCaption(IReadOnlyList<string>? dependsOn, bool realised) =>
        string.Join(" · ", new[]
        {
            dependsOn is { Count: > 0 } ? $"depends on {string.Join(", ", dependsOn)}" : null,
            realised ? null : "not built"
        }.OfType<string>()) is { Length: > 0 } caption ? caption : null;

    /// <summary>
    /// The rounds in which a release reaches the version's slots, earliest first. They are worked out by the one rule
    /// that every release and provision uses, so the card shows what they will do.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<string>> RoundsOf(IGetEnvironment_Environment_Versions version) =>
        SlotOrder.Rounds(version.Slots.Select(slot => new OrderedSlot(slot.Name, slot.DependsOn ?? [])));

    private static IReadOnlyList<IInputDefinitionFields> InputsAt(IBlueprintVersionContract contract, string level) =>
        LevelContract.InputsAt(contract, level);

    private static IReadOnlyList<IOutputDefinitionFields> OutputsAt(IBlueprintVersionContract contract, string level) =>
        LevelContract.OutputsAt(contract, level);

    /// <summary>
    /// The outputs that the blueprint leaves to each environment to declare, the foundation's outputs first. The
    /// version declares each one for every slot, and a slot may publish its own value instead.
    /// </summary>
    private static IReadOnlyList<IOutputDefinitionFields> ToDeclare(IBlueprintVersionContract contract) =>
        [.. LevelContract.EveryOutput(contract).Select(at => at.Output).Where(output => output.Source is IDeclaredOutputFields)];

    /// <summary>A declared value as stored — its JSON and whether it is shown at all.</summary>
    private sealed record DeclaredOutputValue(string Json, bool Sensitive);

    /// <summary>
    /// One output name that a slot publishes a value for: the value the version declares for every slot, and this
    /// slot's own value.
    /// </summary>
    private sealed record SlotDeclaration(
        string Name,
        string? TypeSchema,
        bool Asked,
        DeclaredOutputValue? Version,
        DeclaredOutputValue? Override);

    /// <summary>
    /// Every output left to the environment, with the version's value and the slot's value. Then every name that the
    /// slot publishes but the blueprint does not ask for, because whatever runs in the slot still reads it.
    /// </summary>
    private IReadOnlyList<SlotDeclaration> SlotDeclarations(
        IBlueprintVersionContract contract,
        IGetEnvironment_Environment_EffectiveVersion_Slots slot)
    {
        var declared = (Selected?.DeclaredOutputs ?? [])
            .ToDictionary(output => output.Name, output => new DeclaredOutputValue(output.Json, output.Sensitive), StringComparer.Ordinal);
        var overrides = (slot.OutputOverrides ?? [])
            .ToDictionary(output => output.Name, output => new DeclaredOutputValue(output.Json, output.Sensitive), StringComparer.Ordinal);
        var asked = ToDeclare(contract);

        return
        [
            .. asked.Select(output => new SlotDeclaration(
                output.Name, output.TypeSchema, Asked: true, declared.GetValueOrDefault(output.Name), overrides.GetValueOrDefault(output.Name))),
            .. overrides.Where(entry => asked.All(output => output.Name != entry.Key))
                .Select(entry => new SlotDeclaration(entry.Key, null, Asked: false, declared.GetValueOrDefault(entry.Key), entry.Value))
        ];
    }

    /// <summary>What the version declares for its blueprint's outputs, by name.</summary>
    private IReadOnlyDictionary<string, string?> Declared =>
        (Selected?.DeclaredOutputs ?? []).ToDictionary(output => output.Name, output => (string?)output.Json, StringComparer.Ordinal);

    private IReadOnlySet<string> DeclaredSensitive =>
        (Selected?.DeclaredOutputs ?? []).Where(output => output.Sensitive).Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

    private EventCallback EditInputCallback(string? slotName, string input) =>
        EventCallback.Factory.Create(this, () => OnEditInput.InvokeAsync((slotName, input)));

    private EventCallback EditOutputCallback(string? slotName, string output) =>
        EventCallback.Factory.Create(this, () => OnEditOutput.InvokeAsync((slotName, output)));

    /// <summary>
    /// The key that a slot names a target under, in the form a module's providers map writes it, for example
    /// <c>aws.network</c>.
    /// </summary>
    private static string SlotKey(ISlotTargetFields entry) =>
        entry.Alias is null ? entry.Target?.Provider ?? "?" : $"{entry.Target?.Provider ?? "?"}.{entry.Alias}";

    private EventCallback EditTargetCallback(string key) =>
        EventCallback.Factory.Create(this, () => OnEditTarget.InvokeAsync(key));

    private EventCallback EditSlotCallback(string slotName) =>
        EventCallback.Factory.Create(this, () => OnEditSlot.InvokeAsync(slotName));
}
