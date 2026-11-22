using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Artifacts;

/// <summary>What the artifact statuses mean to somebody about to deploy one, and the list a filter offers.</summary>
public static class ArtifactStatuses
{
    /// <summary>The statuses a filter offers — the names a filter argument takes, in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<ArtifactStatus>();

    /// <summary>What the status means for somebody about to deploy it.</summary>
    public static string Explain(ArtifactStatus status) => status switch
    {
        ArtifactStatus.Available => "Retrievable and permitted to deploy.",
        ArtifactStatus.Quarantined => "Blocked from deployment by decision — a disclosed CVE, a leaked secret, a bad build.",
        ArtifactStatus.Unavailable => "Gone from the registry. Nothing can pull it, whatever anybody decides."
    };
}

/// <summary>How an artifact is named where a page names it: by its tag, else by the start of its digest.</summary>
public static class ArtifactNames
{
    /// <summary>What an artifact is called in a table: its tag, else the start of its digest.</summary>
    public static string Of(string? tag, string digest) => tag ?? ShortDigest(digest);

    /// <summary>
    /// A digest short enough for a table and long enough to tell two apart: the algorithm and twelve hex
    /// characters, which is what registries show.
    /// </summary>
    public static string ShortDigest(string digest)
    {
        var colon = digest.IndexOf(':');
        var hex = colon >= 0 ? digest[(colon + 1)..] : digest;
        var algorithm = colon >= 0 ? digest[..colon] : null;
        var shortHex = hex.Length > 12 ? hex[..12] : hex;
        return algorithm is null ? shortHex : $"{algorithm}:{shortHex}";
    }
}
