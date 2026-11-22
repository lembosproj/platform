using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>Whether a release has tests of its own: a pod or job its chart marks with Helm's test hook.</summary>
internal static class ReleaseTests
{
    /// <param name="hooks">The hooks the release recorded, as <c>helm get hooks</c> prints them.</param>
    /// <remarks>
    /// The hooks that count are <c>test</c>, and <c>test-success</c> from Helm 2, which Helm still runs. A chart with
    /// none is not tested: running <c>helm test</c> for it would show nothing and cost a call to the cluster.
    /// </remarks>
    public static bool ArePresent(string hooks) =>
        ManifestFingerprintResolver.Documents(hooks, releaseNamespace: null).Any(document =>
            YamlJson.ObjectOf(document.Text)?["metadata"]?["annotations"]?["helm.sh/hook"] is JsonValue hook
            && hook.ToString().Split(',').Select(kind => kind.Trim()).Any(kind => kind is "test" or "test-success"));
}
