namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How many slots of an environment a workload occupies.
/// </summary>
/// <remarks>
/// A closed set in the domain: an enum. A resource type and a size class are different. They are free strings, and the
/// platform gives them a meaning per environment. So this is the one part of a spec that a form may offer as a list.
/// Offering the others as lists would invent a vocabulary that the platform never agreed to.
/// <para>
/// The strings are the domain's own spelling, because they are compared, not parsed. The schema types the field as
/// <c>String!</c>, and the server would refuse a lower-cased spelling after the round trip.
/// </para>
/// </remarks>
public static class InstanceTopologyTypes
{
    public const string Singleton = "Singleton";
    public const string AllSlots = "AllSlots";
    public const string SelectedSlots = "SelectedSlots";

    /// <summary>
    /// One slot, then all slots, then the conditional choice: from the narrowest choice to the most involved.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Singleton, AllSlots, SelectedSlots];

    /// <summary>The type that requires a selector. It is refused without one.</summary>
    public static bool IsSelected(string? type) =>
        string.Equals(type, SelectedSlots, StringComparison.OrdinalIgnoreCase);

    /// <summary>What choosing each one means, in terms of what actually gets created.</summary>
    public static string Explain(string? type) => type switch
    {
        Singleton => "One instance per environment, in its first active slot — however many slots it has.",
        AllSlots => "One instance in every slot of the environment.",
        SelectedSlots => "Only in slots carrying the dimensions below — how a workload under a regional rule runs just where that rule holds.",
        _ => string.Empty
    };

    /// <summary>How it reads in a sentence about an existing version.</summary>
    public static string Describe(string? type, int selectorCount) => type switch
    {
        Singleton => "One instance per environment",
        AllSlots => "One instance per slot",
        SelectedSlots => selectorCount == 1
            ? "Selected slots · 1 dimension"
            : $"Selected slots · {selectorCount} dimensions",
        _ => type ?? "—"
    };
}
