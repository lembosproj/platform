using Lembos.Orchestrator.GraphQL.Client;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How an environment is provisioned and shared.
/// </summary>
/// <remarks>
/// Not the same axis as <see cref="EnvironmentStages"/>. Mixing the two up is the mistake the domain warns about.
/// A type says how an environment came to exist. A stage says how much it matters. An ephemeral PR environment and
/// a shared integration environment are both development.
/// </remarks>
public static class EnvironmentTypes
{
    public const string Shared = "Shared";
    public const string Dedicated = "Dedicated";

    public static IReadOnlyList<string> All { get; } = [Shared, Dedicated];
}

/// <summary>
/// Where an environment sits in the delivery pipeline, ascending toward production.
/// </summary>
/// <remarks>
/// A closed set in the domain, because policies and placement rules match on it. A guardrail scoped to production
/// has to match every environment that is in production, whatever the person who created it typed. The wire values
/// are the short spellings. The domain reads <c>production</c>, <c>live</c> and the other aliases as those short
/// values, so a filter must send the short one.
/// </remarks>
public static class EnvironmentStages
{
    public const string Development = "dev";
    public const string Test = "test";
    public const string Staging = "staging";
    public const string Production = "prod";

    /// <summary>In pipeline order. Promotion moves a release from a lower one to a higher one.</summary>
    public static IReadOnlyList<string> All { get; } = [Development, Test, Staging, Production];

    /// <summary>How a stage is written for a reader, rather than for the wire.</summary>
    public static string Label(string? stage) => stage switch
    {
        Development => "Development",
        Test => "Test",
        Staging => "Staging",
        Production => "Production",
        _ => stage ?? string.Empty
    };

    public static bool IsProduction(string? stage) =>
        string.Equals(stage, Production, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Whether an environment may still be published into and realised from.
/// </summary>
/// <remarks>
/// Two values, not six. Whether an environment is <em>usable</em> is not a property of the environment. It is a
/// fact about its realisations. One verdict on the environment could only say that all of it is up or down. Neither
/// is true of an environment whose German slot is failing while the rest is fine. The operational states are on
/// <see cref="InstanceLifecycles"/>.
/// </remarks>
public static class EnvironmentStatuses
{
    /// <summary>The statuses a filter offers: the names a filter argument takes, in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<EnvironmentStatus>();
}

/// <summary>
/// The slot states, and what each means to somebody deciding between them.
/// </summary>
/// <remarks>
/// The words come from Kubernetes, where a node is cordoned and drained, because the people who act on a slot
/// already use them. A state belongs to the slot instance, and the schema gives it a type. The two names as strings
/// are for the designer. Its <c>DesignSlot</c> is shared with the server (ADR005) and carries a state as the domain
/// spells it.
/// </remarks>
public static class SlotStates
{
    public const string Cordoned = nameof(SlotStatus.Cordoned);
    public const string Draining = nameof(SlotStatus.Draining);

    /// <summary>The implicit slot an undivided environment declares.</summary>
    public const string DefaultSlotName = "default";

    public static string Describe(SlotStatus? state) => state switch
    {
        SlotStatus.Cordoned => "Cordoned — nothing new is scheduled here; what stands here stays and is kept current.",
        SlotStatus.Draining => "Draining — what stands here has to leave. Nothing is rolled out to it, and no release naming it is triggered.",
        _ => "Schedulable — new placements may land here."
    };

    public static Color ColourOf(SlotStatus? state) => state switch
    {
        SlotStatus.Cordoned => Color.Warning,
        SlotStatus.Draining => Color.Error,
        _ => Color.Success
    };

    /// <summary>What the state means for a slot that is built, or is not built yet.</summary>
    /// <remarks>
    /// Placement needs the slot to be built as well as schedulable. "May land here", shown for a slot that is still
    /// being built or is being recreated after a teardown, would promise what the server then refuses.
    /// </remarks>
    public static string Describe(SlotStatus? state, bool stands) => stands
        ? Describe(state)
        : state switch
        {
            SlotStatus.Cordoned => "Cordoned — nothing new is scheduled here, even once it is built.",
            SlotStatus.Draining => Describe(state),
            _ => "Schedulable once it is built — nothing can be placed here until the slot stands."
        };

    public static Color ColourOf(SlotStatus? state, bool stands) =>
        !stands && state is not (SlotStatus.Cordoned or SlotStatus.Draining) ? Color.Default : ColourOf(state);
}

/// <summary>What a placement in a draining slot needs before it is gone, in a word or two.</summary>
public static class SlotOccupants
{
    /// <summary>
    /// The server's decision on how the placement leaves, as a slot's drain plan and a drain's step show it.
    /// </summary>
    public static string Needs(SlotOccupantAction action) => action switch
    {
        SlotOccupantAction.TearDown => "terminated",
        SlotOccupantAction.NewSpecVersion => "a new spec version",
        SlotOccupantAction.PlaceElsewhere => "placing elsewhere",
        SlotOccupantAction.Decommission => "a decommission",
        SlotOccupantAction.DeletionProtected => "deletion protected",
        _ => "leaving"
    };
}
