using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// Maps a spec version's inputs from the wire into the domain. It also maps the input values that an environment
/// slot supplies, because they are written in the same grammar.
/// </summary>
internal static class SpecVersionInputMapping
{
    /// <summary>
    /// The blueprint version a spec version is written against. It is required. An empty id is refused here rather
    /// than by the aggregate, so the message names the field that the caller actually sent.
    /// </summary>
    internal static EntityRef ToBlueprintVersionRef(Guid blueprintVersionId) =>
        blueprintVersionId == Guid.Empty
            ? throw new OrchestratorDomainException(
                "A spec version must name the blueprint version it is written against.")
            : EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId);

    /// <summary>
    /// The wire's values into the domain's. Every refusal comes from the domain, so a value refused here is refused for
    /// the same reason and with the same words as one written by any other route.
    /// </summary>
    internal static IReadOnlyList<InputValue> ToInputValues(
        IReadOnlyList<InputValueInput>? values) =>
        values is null or []
            ? []
            : [.. values.Select(ValueExpressionMapping.ToInputValue)];

    internal static SecretReference ToSecretReference(SecretReferenceDto secret) =>
        new(secret.VaultPath?.Trim() ?? string.Empty, secret.Key?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(secret.Version) ? null : secret.Version.Trim());

    internal static SecretReferenceDto ToSecretReferenceDto(SecretReference secret) =>
        new(secret.VaultPath, secret.Key, secret.VaultVersion);

    /// <summary>A value as the API shows it: its name and its expression.</summary>
    internal static InputValueDto ToInputValueDto(InputValue value) =>
        new(value.Name, ValueExpressionProjection.Model(value.Expression));

    internal static RetentionPolicy? ToRetentionPolicy(RetentionPolicyInput? retention) =>
        retention is null
            ? null
            : new RetentionPolicy(
                retention.DeletionProtected,
                retention.OrphanGrace,
                retention.SnapshotBeforeDecommission);

    /// <summary>
    /// The wire's entries into the domain's intent. Null when there are none, because a version that places nowhere
    /// records no intent rather than an empty one.
    /// </summary>
    internal static PlacementIntent? ToPlacementIntent(IReadOnlyList<PlacementIntentEntryInput>? entries) =>
        entries is null or []
            ? null
            : new PlacementIntent(entries.Select(entry => new PlacementIntentEntry(
                EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId),
                entry.SlotNames ?? [],
                ToInputValues(entry.InputOverrides),
                entry.SlotOverrides?.ToDictionary(slot => slot.SlotName, slot => ToInputValues(slot.InputValues)),
                slotRounds: entry.SlotRounds)));

    internal static IReadOnlyList<(EntityRef Environment, IReadOnlyList<string> Slots, IReadOnlyList<IReadOnlyList<string>>? Rounds)>?
        ToPlacement(IReadOnlyList<SpecPlacementInput>? placement) =>
        placement is null or []
            ? null
            : [.. placement.Select(entry => (
                EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId),
                (IReadOnlyList<string>)entry.SlotNames,
                entry.SlotRounds))];

    internal static IReadOnlyDictionary<EntityRef, IReadOnlyList<InputValue>>? ToOverrides(
        IReadOnlyList<EnvironmentInputOverridesInput>? overrides)
    {
        if (overrides is null or [])
            return null;

        // Two entries for one environment would leave which one wins to their order on the wire.
        if (overrides.GroupBy(entry => entry.EnvironmentId).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new OrchestratorDomainException(
                $"Overrides name environment '{twice.Key}' twice; give each environment one set.");
        }

        return overrides.ToDictionary(
            entry => EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId),
            entry => ToInputValues(entry.InputValues));
    }

    internal static IReadOnlyDictionary<(EntityRef Environment, string Slot), IReadOnlyList<InputValue>>? ToSlotOverrides(
        IReadOnlyList<SlotInputOverridesInput>? overrides)
    {
        if (overrides is null or [])
            return null;

        // Two entries for one slot would leave which one wins to their order on the wire.
        if (overrides.GroupBy(entry => (entry.EnvironmentId, Slot: SlotDefinition.NormaliseName(entry.SlotName)))
                .FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new OrchestratorDomainException(
                $"Overrides name slot '{twice.Key.Slot}' of environment '{twice.Key.EnvironmentId}' twice; give each slot one set.");
        }

        return overrides.ToDictionary(
            entry => (EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId), SlotDefinition.NormaliseName(entry.SlotName)),
            entry => ToInputValues(entry.InputValues));
    }

    /// <summary>Each environment's rules, for the environments that have any.</summary>
    internal static IReadOnlyDictionary<EntityRef, IReadOnlyList<InputMergeRule>>? ToRules(
        IReadOnlyList<EnvironmentInputOverridesInput>? overrides) =>
        overrides?.Where(entry => entry.Rules is { Count: > 0 })
            .ToDictionary(
                entry => EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId),
                entry => ToRules(entry.Rules!));

    /// <summary>Each slot's rules, for the slots that have any.</summary>
    internal static IReadOnlyDictionary<(EntityRef Environment, string Slot), IReadOnlyList<InputMergeRule>>? ToSlotRules(
        IReadOnlyList<SlotInputOverridesInput>? overrides) =>
        overrides?.Where(entry => entry.Rules is { Count: > 0 })
            .ToDictionary(
                entry => (EntityRef.To(DeliveryEntityTypes.Environment, entry.EnvironmentId), SlotDefinition.NormaliseName(entry.SlotName)),
                entry => ToRules(entry.Rules!));

    private static IReadOnlyList<InputMergeRule> ToRules(IReadOnlyList<InputMergeRuleInput> rules) =>
        [.. rules.Select(rule => new InputMergeRule(rule.InputName, RequestMapping.ToEnum<InputMergeMode>(rule.Mode, "merge rule mode"), rule.Key))];

    internal static ReleaseGraph? ToReleaseGraph(ReleaseGraphInput? graph) =>
        graph is null || graph.Nodes is null or []
            ? null
            : new ReleaseGraph(
                graph.Nodes.Select(node => new ReleaseNode(
                    node.Key, EntityRef.To(DeliveryEntityTypes.Environment, node.EnvironmentId))),
                (graph.Edges ?? []).Select(edge => new ReleaseEdge(edge.FromKey, edge.ToKey)));
}
