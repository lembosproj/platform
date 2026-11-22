using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// What a chart's release installed, in the form a deployment keeps it: each object of its manifest
/// (<c>helm get manifest</c>) as helm wrote it, read as JSON, with a Secret's values hidden.
/// </summary>
/// <remarks>
/// The manifest is what Lembos applied, not what the cluster holds now. A drift check reads what the cluster holds
/// (ADR005). The manifest lacks the marks helm puts on every object, which no chart writes. No status is kept: a status
/// is the cluster's account of an object at one moment, so a status that a chart writes says nothing that stays true.
/// The drift check leaves it out too.
/// </remarks>
internal static class ReleaseManifestReader
{
    /// <param name="manifest">What the release installed, as <c>helm get manifest</c> prints it.</param>
    public static (IReadOnlyList<StandingResource> Listed, int Omitted) Standing(string manifest, string releaseNamespace) =>
        StandingResource.Bounded(ManifestFingerprintResolver.Documents(manifest, releaseNamespace).Select(document =>
        {
            var address = KubernetesDriftReader.AddressOf(document.Named);

            if (YamlJson.ObjectOf(document.Text) is not { } written)
                return new StandingResource(address, Kubernetes: document.Named);

            written.Remove("status");

            var (held, sensitive) = KubernetesDriftReader.Masked(written, document.Named, changed: []);

            return new StandingResource(
                address, KubernetesDriftReader.Kept(held), sensitive.Count == 0 ? null : sensitive, document.Named);
        }));
}
