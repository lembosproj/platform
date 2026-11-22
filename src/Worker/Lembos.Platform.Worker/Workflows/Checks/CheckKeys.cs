namespace Lembos.Platform.Worker.Workflows.Checks;

/// <summary>What a connection check is about, as the Orchestrator names its subject's type.</summary>
internal static class CheckSubjects
{
    public const string ExecutionTarget = "execution-target";
    public const string Credential = "credential";
    public const string BlueprintVersion = "blueprint-version";
}

/// <summary>The group and step keys of a connection check, as the Orchestrator lays them out.</summary>
/// <remarks>
/// A copy of the Orchestrator's <c>CheckConnectionWorkflow.GroupKeys</c> and <c>StepKeys</c>, because the worker
/// references nothing of its domain. A key that no longer matches raises no error. Its step is left for the last sweep,
/// which ends it as not reached.
/// </remarks>
internal static class CheckKeys
{
    // ── Groups ──

    public const string Target = "target";
    public const string Identity = "identity";
    public const string Directory = "directory";
    public const string Candidate = "candidate";
    public const string Version = "version";

    private const string SourceAccessPrefix = "source-access/";

    // ── Steps ──

    /// <summary>The one step of a target's or a credential use's group.</summary>
    public const string Probe = "probe";

    /// <summary>A version's own tool's artifact, or a proposed source's.</summary>
    public const string Fetch = "fetch";

    public const string FetchSlot = "fetch-slot";

    /// <summary>The group of a credential's use on one type of source host — <c>Git</c> or <c>Oci</c>.</summary>
    public static string SourceAccess(string sourceType) => SourceAccessPrefix + sourceType;

    /// <summary>The type of source host a source-access group asks about; null for any other group.</summary>
    public static string? SourceTypeOf(string groupKey) =>
        groupKey.StartsWith(SourceAccessPrefix, StringComparison.Ordinal) && groupKey.Length > SourceAccessPrefix.Length
            ? groupKey[SourceAccessPrefix.Length..]
            : null;
}
