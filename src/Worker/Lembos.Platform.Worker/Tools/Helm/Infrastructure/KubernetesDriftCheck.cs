using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// A chart's drift check against its cluster (ADR005): each object of what the release installed, compared with the
/// object as it is now, and each object marked as the release's that the release does not install. Nothing is
/// written.
/// </summary>
/// <remarks>
/// <b>The release's own manifest</b> (<c>helm get manifest</c>) is what is compared, not a fresh render. What the
/// chart would install now is decided by the versions and the inputs. The check compares what is in the cluster now
/// with what was applied.
/// <para>
/// <b>Each object is applied as a dry run</b> as helm's field manager, forced, and the answer is compared with the
/// object as it is now (<see cref="KubernetesDriftReader"/>). The cluster fills in its defaults on both sides, so a
/// field differs only where the chart sets it and something else changed it.
/// </para>
/// <para>
/// <b>Extra objects are looked for among the kinds the release has</b>, in the namespaces it installs them in. An
/// extra object is marked as this instance's (<c>lembos.dev/instance</c>, <see cref="InstanceMark"/>), or carries
/// helm's marks for this release (<c>meta.helm.sh/release-name</c> and <c>release-namespace</c>), and its manifest
/// does not hold it. Helm's marks still count, for a release installed before Lembos marked its objects. A kind the
/// release no longer has at all is not listed.
/// </para>
/// </remarks>
internal static class KubernetesDriftCheck
{
    private const string ReleaseNameMark = "meta.helm.sh/release-name";
    private const string ReleaseNamespaceMark = "meta.helm.sh/release-namespace";

    /// <param name="manifest">What the release installed, as <c>helm get manifest</c> prints it.</param>
    /// <param name="mark">
    /// What marks the instance's objects; null for work asked for before Lembos marked objects.
    /// </param>
    /// <param name="onLine">Told one line per object, as the step's transcript.</param>
    public static async Task<DriftFindings> CheckAsync(
        KubeApi api,
        string manifest,
        string release,
        string releaseNamespace,
        InstanceMark? mark,
        IReadOnlyList<ObjectDriftIgnore> ignores,
        Action<string> onLine,
        CancellationToken ct)
    {
        var documents = ManifestFingerprintResolver.Documents(manifest, releaseNamespace);
        List<DriftedResource> drifted = [];
        List<UnchangedResource> unchanged = [];
        HashSet<string> installed = new(StringComparer.Ordinal);
        HashSet<(string Path, KubeApi.ApiResource Resource)> kinds = [];

        onLine($"Comparing the {documents.Count} objects release '{release}' installed with the cluster.");

        foreach (var (text, written) in documents)
        {
            if (await api.ResourceOfAsync(written.ApiVersion, written.Kind, ct) is not { } resource)
            {
                // The cluster no longer serves the kind at all — its definition was taken away — so no object of it stands.
                var unknown = written;
                var unknownAddress = KubernetesDriftReader.AddressOf(unknown);
                installed.Add(unknownAddress);
                drifted.Add(KubernetesDriftReader.Gone(unknown, unknownAddress, applied: null));
                onLine($"{unknownAddress}: deleted. The cluster serves no {written.Kind} in {written.ApiVersion ?? "v1"}.");
                continue;
            }

            // Where it lives is the cluster's to say: a kind the cluster serves outside namespaces has none.
            var objectNamespace = resource.Namespaced ? written.Namespace ?? releaseNamespace : null;
            var named = written with { Namespace = objectNamespace };
            var address = KubernetesDriftReader.AddressOf(named);
            var path = resource.PathOf(objectNamespace, named.Name);

            installed.Add(address);
            kinds.Add((resource.PathOf(objectNamespace), resource));

            var live = await api.GetAsync(path, ct);
            var (applied, refusal, fields) = await api.ApplyDryRunAsync(path, text, ct);

            if (applied is not null)
                KubernetesDriftReader.StampHelmMarks(applied, release, releaseNamespace);

            if (live is null)
            {
                drifted.Add(KubernetesDriftReader.Gone(named, address, applied));
                onLine($"{address}: deleted.");
            }
            else if (applied is null)
            {
                drifted.Add(KubernetesDriftReader.Refused(named, address, fields, live));
                onLine($"{address}: drifted. Its manifest cannot be applied over it as it stands: {refusal}");
            }
            else if (KubernetesDriftReader.Compare(named, address, applied, live, ignores) is var (changed, same) && changed is not null)
            {
                drifted.Add(changed);
                onLine($"{address}: drifted at {string.Join(", ", changed.Attributes)}.{NotCounted(changed.LeftOut)}");
            }
            else
            {
                unchanged.Add(same!);
                onLine($"{address}: unchanged.{NotCounted(same!.LeftOut)}");
            }
        }

        foreach (var (listPath, resource) in kinds)
        {
            foreach (var item in await api.ListAsync(listPath, resource, ct))
            {
                if (item["metadata"] is not JsonObject metadata || !IsTheReleases(metadata, release, releaseNamespace, mark))
                    continue;

                var named = new KubernetesObject(
                    item["apiVersion"]?.GetValue<string>(), resource.Kind, metadata["namespace"]?.GetValue<string>(),
                    metadata["name"]?.GetValue<string>() ?? string.Empty);
                var address = KubernetesDriftReader.AddressOf(named);

                if (!installed.Add(address))
                    continue;

                drifted.Add(KubernetesDriftReader.Extra(named, address, item));
                onLine($"{address}: extra. It is marked as the release's, but the release does not install it.");
            }
        }

        return DriftFindings.Bounded(drifted, unchanged);
    }

    /// <summary>
    /// What changed and is not counted, as the end of a line:
    /// <c> Changed and not counted, as a rule leaves it out: /spec/replicas.</c>
    /// </summary>
    private static string NotCounted(IReadOnlyList<LeftOutChange>? leftOut) =>
        leftOut is { Count: > 0 } changes
            ? $" Changed and not counted, as a rule leaves it out: {string.Join(", ", changes.Select(change => change.Path))}."
            : string.Empty;

    /// <summary>Whether an object is marked as this instance's, or carries helm's marks for this release.</summary>
    internal static bool IsTheReleases(JsonObject metadata, string release, string releaseNamespace, InstanceMark? mark) =>
        (mark is not null
         && metadata["labels"] is JsonObject labels
         && labels[InstanceMark.InstanceLabel]?.GetValue<string>() == mark.InstanceId.ToString())
        || (metadata["annotations"] is JsonObject marks
            && marks[ReleaseNameMark]?.GetValue<string>() == release
            && marks[ReleaseNamespaceMark]?.GetValue<string>() == releaseNamespace);
}
