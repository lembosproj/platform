using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// Placement rules seeded on startup. One: a permissive floor that admits any workload to any environment and caps
/// nothing.
/// </summary>
/// <remarks>
/// With no rule at all, every placement would be refused, so a fresh install could deploy nothing (ADR005). The
/// floor's selectors are unrestricted and its priority is 0. Specificity is compared before priority, so every other
/// rule wins over it. It sets no slot ceiling, because a ceiling on a rule that matches everything would cap every
/// workload.
/// <para>
/// That production runs only on hardened, backed-up targets is not a placement rule. It is a target requirement on
/// the production environment's own version, read once when the environment is realised.
/// </para>
/// </remarks>
public static class BuiltInPlacementRules
{
    public static readonly Guid DefaultPlacementRuleId = Guid.Parse("00000000-0000-0000-0000-000000000403");

    public const string BuiltInNamespace = "lembos";
    public const string DefaultPlacementRuleName = "default-placement";

    public static IReadOnlyList<PlacementRuleSeedDefinition> GetDefaults(Guid ownerId) =>
    [
        new(
            DefaultPlacementRuleId,
            QualifiedName.In(BuiltInNamespace, DefaultPlacementRuleName),
            "Any workload may be placed in any environment. A floor, so a fresh platform can " +
            "deploy; narrower rules override it. It caps nothing — how many slots a workload " +
            "occupies is its own spec version's declaration.",
            ownerId,
            WorkloadSelector.Any,
            EnvironmentSelector.Any,
            PlacementMode.Allow,
            AllowedSlots: [],
            Priority: 0)
    ];
}

public sealed record PlacementRuleSeedDefinition(
    Guid Id,
    QualifiedName Name,
    string? Description,
    Guid OwnerId,
    WorkloadSelector WorkloadSelector,
    EnvironmentSelector EnvironmentSelector,
    PlacementMode Mode,
    IReadOnlyList<SlotReference> AllowedSlots,
    int Priority)
{
    public PlacementRule Materialize(Guid? createdById = null) =>
        PlacementRule.CreateSeeded(
            Id, Name, OwnerId, WorkloadSelector, EnvironmentSelector, Mode, AllowedSlots, Priority,
            Description, createdById);
}
