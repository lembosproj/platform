using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>The label of a step that fetches a source: what it gets, with the action its type of source does.</summary>
/// <remarks>
/// The label is written from the source when the workflow is made. A source changed before the step runs is fetched as
/// it is then.
/// </remarks>
internal static class FetchLabel
{
    public static string Of(BlueprintArtifactSource source)
    {
        var path = source.Path is { Length: > 0 } inside ? $"//{inside.Trim('/')}" : string.Empty;

        return source switch
        {
            OciSource oci => $"Pull {oci.Address}:{oci.Tag}{path}",
            GitSource git => $"Clone {Repository(git.Url)}{path} at {git.Ref}",
            _ => $"Fetch {source.Address}{path}"
        };
    }

    // The host and path of a web URL, which is how a repository is named in conversation; anything else as written.
    private static string Repository(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? $"{uri.Host}{uri.AbsolutePath.TrimEnd('/')}"
            : location;
}
