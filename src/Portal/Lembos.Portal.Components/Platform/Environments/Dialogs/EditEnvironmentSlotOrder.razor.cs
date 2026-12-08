using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class EditEnvironmentSlotOrder : EnvironmentDraftSheet
{
    private const string Together = "together";
    private const string InTurn = "in-turn";
    private const string Picked = "picked";

    /// <summary>
    /// The slots that each slot depends on, by name, as the sheet arranges them. Each list is in the draft's slot
    /// order.
    /// </summary>
    private Dictionary<string, List<string>> _dependsOn = new(StringComparer.Ordinal);

    private bool _prepared;

    /// <summary>
    /// The draft's slot names in the draft's own order. The rows, the options and the saved lists keep this order.
    /// </summary>
    private IReadOnlyList<string> Names => [.. (Version?.Slots ?? []).Select(slot => slot.Name)];

    /// <summary>Which arrangement the order has, so that its radio button shows as chosen.</summary>
    private string Shape =>
        _dependsOn.Values.All(dependsOn => dependsOn.Count == 0) ? Together
        : IsInTurn ? InTurn
        : Picked;

    /// <summary>Whether each slot depends on exactly the one before it, and the first depends on none.</summary>
    private bool IsInTurn =>
        Names.Select((name, index) => index == 0
                ? _dependsOn[name].Count == 0
                : _dependsOn[name] is [var only] && only == Names[index - 1])
            .All(matches => matches);

    /// <summary>
    /// A slot that depends on itself through the slots it depends on. No release could follow such an order. Null
    /// where there is no such slot.
    /// </summary>
    private string? Cycle => SlotOrder.FindCycle(Ordered(_dependsOn));

    protected override Task OnReadAsync(IGetEnvironment_Environment_Versions version)
    {
        if (!_prepared)
        {
            _prepared = true;

            var names = version.Slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal);

            // A name no slot of the draft carries any longer is no order: the server would refuse it on save.
            _dependsOn = version.Slots.ToDictionary(
                slot => slot.Name,
                slot => (slot.DependsOn ?? []).Where(names.Contains).ToList(),
                StringComparer.Ordinal);
        }

        return Task.CompletedTask;
    }

    private IEnumerable<OrderedSlot> Ordered(IReadOnlyDictionary<string, List<string>> dependsOn) =>
        Names.Select(name => new OrderedSlot(name, dependsOn.GetValueOrDefault(name) ?? []));

    private IReadOnlyCollection<string?> SelectedFor(string slot) => [.. _dependsOn[slot]];

    private EventCallback<IReadOnlyCollection<string?>?> DependsOnChanged(string slot) =>
        EventCallback.Factory.Create<IReadOnlyCollection<string?>?>(this, picked =>
        {
            var chosen = (picked ?? []).OfType<string>().ToHashSet(StringComparer.Ordinal);
            _dependsOn[slot] = [.. Names.Where(chosen.Contains)];
        });

    /// <summary>
    /// Whether depending on the candidate slot would close a loop. Such a slot is offered disabled rather than hidden,
    /// so the reader still sees every other slot as a choice.
    /// </summary>
    private bool WouldCycle(string slot, string candidate)
    {
        if (_dependsOn[slot].Contains(candidate, StringComparer.Ordinal))
            return false;

        var trial = _dependsOn.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal);
        trial[slot].Add(candidate);

        return SlotOrder.FindCycle(Ordered(trial)) is not null;
    }

    /// <summary>
    /// Where a slot is placed in the order: with the first, or after the slots it waits for. Null while the order has a
    /// loop.
    /// </summary>
    private string? Placement(string slot)
    {
        if (Cycle is not null)
            return null;

        var before = SlotOrder.WaitsFor(Ordered(_dependsOn), Names)[slot];

        return before.Count == 0 ? "Goes with the first" : $"After {string.Join(", ", before)}";
    }

    /// <summary>
    /// Choosing "one after another" keeps the order in which the slots are reached now, and makes each slot depend on
    /// the one before it.
    /// </summary>
    private void ShapeChanged(string? shape)
    {
        if (shape == Together)
        {
            foreach (var name in Names)
                _dependsOn[name] = [];
        }
        else if (shape == InTurn)
        {
            IReadOnlyList<string> order = Cycle is null
                ? [.. SlotOrder.Rounds(Ordered(_dependsOn)).SelectMany(round => round)]
                : Names;

            for (var index = 0; index < order.Count; index++)
                _dependsOn[order[index]] = index == 0 ? [] : [order[index - 1]];
        }
    }

    private async Task SaveOrder()
    {
        await Act(async () => MutationOutcome.From(await Orchestrator.SetEnvironmentDraftSlotOrder.ExecuteAsync(new SetEnvironmentDraftSlotOrderInput
        {
            Id = EnvironmentId,
            VersionId = VersionId,
            Order = [.. Names.Select(name => new SlotOrderInput { SlotName = name, DependsOn = [.. _dependsOn[name]] })],
            ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
        }), data => data.SetEnvironmentDraftSlotOrder));

        if (Refusal is null)
            Dialog.Close(DialogResult.Ok(true));
    }
}
