namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// The sections a blueprint draft's readiness names, with the titles of the cards on its version page. A reader finds
/// the card a note is about by its name, and a CLI prints the same words.
/// </summary>
public static class BlueprintSections
{
    public const string Artifact = "The artifact";
    public const string Applying = "Applying it";
    public const string Inputs = "Inputs";
    public const string Outputs = "Outputs";
    public const string SlotApplying = "Applying it at a slot";
    public const string SlotInputs = "Slot inputs";
    public const string SlotOutputs = "Slot outputs";
    public const string Dimensions = "Slot dimensions";
    public const string Fallbacks = "Output fallbacks";
    public const string Generates = "Generates";
    public const string Providers = "Providers";
    public const string SlotProviders = "Slot providers";
}
