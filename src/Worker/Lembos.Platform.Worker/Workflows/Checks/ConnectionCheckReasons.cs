using Lembos.Core;
using Lembos.Core.Infrastructure;

namespace Lembos.Platform.Worker.Workflows.Checks;

/// <summary>
/// Why a step of a connection check did no work, as shown to the person reading the check, and when a step after
/// another is not run at all.
/// </summary>
/// <remarks>
/// One place for every reason, so a step the work does not reach always says why, and the decisions the workflow makes
/// from what came before are made by functions it does not otherwise touch.
/// </remarks>
internal static class ConnectionCheckReasons
{
    // ── Subjects ──

    public const string TargetGone = "The target no longer exists.";
    public const string TargetDecommissioned = "The target is decommissioned.";
    public const string CredentialGone = "The credential no longer exists.";
    public const string VersionGone = "The version no longer exists.";

    /// <summary>The attempt itself is gone, so there is nothing a step's answer could be recorded on.</summary>
    public const string CheckGone = "The check no longer exists.";

    public const string NotChecked = "Nothing was checked.";

    public static string NotCheckable(string subjectType) => $"{Article.CapitalBefore(subjectType)} is not something a connection check asks.";

    // ── Credentials ──

    /// <summary>A source-access group whose use was removed between the check being made and its run.</summary>
    public static string NoLongerUsedFor(string sourceType) => $"No longer used for {sourceType} sources.";

    public const string NoLongerReadsDirectory = "No longer reads the directory.";

    // ── Fetches ──

    public const string NothingProposed = "Not fetched: no proposed source is waiting.";
    public const string NoOwnArtifact = "Not fetched: the version names no artifact.";
    public const string NoSlotArtifact = "Not fetched: the version names no artifact for its slot level.";

    public const string NotRecordedWithoutSlot =
        "Not recorded: the version's answer needs its slot level's too, and fetching that failed.";

    /// <summary>Why the slot level's artifact is not fetched after the version's own; null when it is.</summary>
    public static string? SlotNotFetched(CheckStepOutcome own, string? slotQueue) => own switch
    {
        { Failed: true } => "Not fetched: fetching the version's own artifact failed.",
        { Found: null } => "Not fetched: the version's own artifact was not fetched.",
        { Found.Status: not BlueprintVersionAvailability.Available } => "Not fetched: the version's own artifact was not found.",
        _ when slotQueue is null => "Not fetched: the version no longer has a slot level.",
        _ => null
    };

    // ── The last sweep ──

    /// <summary>A step that no part of the workflow knows how to run. It is ended so its attempt can end.</summary>
    public const string NotReached = "Not reached: this check does not know what the step asks.";

    /// <summary>A step left running after its answer was recorded: nothing was found to complete it with.</summary>
    public const string LeftRunning = "Its answer was recorded without ending the step.";
}
