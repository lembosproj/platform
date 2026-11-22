using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>Why an inspect's steps did no work. The person who reads the level's latest reading sees it.</summary>
internal static class InspectReasons
{
    public const string VersionGone = "The version no longer exists.";
    public const string Published = "Not read: the version is published, and its interface is frozen with the rows it has.";
    public const string NoSource = "Not read: the level names no source.";
    public const string NotRead = "Nothing was read.";

    /// <summary>Why the level is not read; null when it is.</summary>
    public static string? Unread(
        IGetBlueprintVersionForToolWork_BlueprintByVersion_Versions? version, bool slotLevel) => version switch
        {
            null => VersionGone,
            { Status: not VersionStatus.Draft } => Published,
            _ when BlueprintTools.SourceAt(version, slotLevel) is null => NoSource,
            _ => null
        };

    // ── The last sweep ──

    public const string NotReached = "Not reached: this inspect does not know what the step asks.";

    /// <summary>For a step that the reading's recording left running, because its last part did not end it.</summary>
    public const string LeftRunning = "Its reading was recorded without ending the step.";
}
