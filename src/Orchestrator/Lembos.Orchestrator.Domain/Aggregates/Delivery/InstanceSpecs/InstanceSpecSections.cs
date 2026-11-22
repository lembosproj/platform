namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// The sections a spec draft's readiness names, titled as its version page titles their cards — so a reader finds
/// the card a note is about by its name, and a CLI prints the same words.
/// </summary>
public static class InstanceSpecSections
{
    public const string BuiltAgainst = "Built against";
    /// <summary>
    /// One section, as on the page: the graph of stages shows where the version runs and how a release walks it.
    /// </summary>
    public const string DestinationsAndReleasePath = "Destinations & release path";
    public const string Inputs = "Inputs";
    public const string Retention = "Retention";
}
