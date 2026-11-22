namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// The sections that an environment draft's readiness names. Each has the title of its card on the version page, so a
/// reader finds the card a note is about, and a CLI prints the same words.
/// </summary>
public static class EnvironmentSections
{
    public const string BuiltFrom = "Built from";
    public const string RunsOn = "Runs on";
    public const string Inputs = "Inputs";
    public const string DeclaredOutputs = "Declared outputs";
    public const string Slots = "Slots";
    public const string SlotInputs = "Slot inputs";
}
