using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// What keeps a chart's rollout from starting, shown while helm waits for it (ADR012). Each warning the cluster raises
/// about the release's workloads — a quota that refuses pods, an image that will not pull, a pod that fits on no node —
/// is shown once, in the upgrade's log.
/// </summary>
/// <remarks>
/// <para>
/// <b>Helm says nothing while it waits.</b> An upgrade with <c>--wait</c> prints only once the release is ready or the
/// wait runs out. Without this, a rollout whose pods the cluster all refused would read as "waiting for the first
/// output" for ten minutes, with the reason only in the cluster's events. Read every few seconds, those events show
/// the reason as it happens.
/// </para>
/// <para>
/// <b>Only the release's own workloads</b>, named in what this upgrade renders, and what they own: a Deployment's
/// ReplicaSets and pods carry its name and a suffix. A namespace that a slot shares holds other placements, and their
/// warnings belong to them. Only warnings raised since the upgrade began are shown, and each only once.
/// </para>
/// <para>
/// It only informs: a warning stops nothing, since a pod refused now may be placed a moment later, and a cluster whose
/// events cannot be read leaves the log as helm leaves it.
/// </para>
/// </remarks>
internal static class RolloutWarnings
{
    /// <summary>The kinds whose objects start pods, and so whose warnings say a rollout is not starting.</summary>
    private static readonly HashSet<string> Workloads =
        new(["Deployment", "StatefulSet", "DaemonSet", "Job", "CronJob", "ReplicaSet", "Pod"], StringComparer.Ordinal);

    /// <summary>How often the events are read while helm waits.</summary>
    internal static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>The workloads <paramref name="rendered"/> holds, by namespace and name.</summary>
    internal static IReadOnlyList<(string Namespace, string Name)> WorkloadsIn(string rendered, string releaseNamespace) =>
    [
        .. ManifestFingerprintResolver.Documents(rendered, releaseNamespace)
            .Where(document => Workloads.Contains(document.Named.Kind))
            .Select(document => (document.Named.Namespace ?? releaseNamespace, document.Named.Name))
            .Distinct()
    ];

    /// <summary>
    /// Every <see cref="Every"/>, shows each warning about <paramref name="workloads"/> raised since
    /// <paramref name="since"/> that it has not shown yet, until <paramref name="ct"/> ends.
    /// </summary>
    public static async Task WatchAsync(
        KubeApi api,
        IReadOnlyList<(string Namespace, string Name)> workloads,
        DateTimeOffset since,
        Action<string> say,
        CancellationToken ct)
    {
        if (workloads.Count == 0)
            return;

        HashSet<string> said = new(StringComparer.Ordinal);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Every, ct);

                foreach (var namespaceName in workloads.Select(workload => workload.Namespace).Distinct(StringComparer.Ordinal))
                {
                    var events = await api.GetAsync(
                        $"api/v1/namespaces/{Uri.EscapeDataString(namespaceName)}/events?fieldSelector=type%3DWarning", ct);

                    foreach (var line in New(events, workloads, since, said))
                        say(line);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException)
            {
                // Only informing: a cluster whose events cannot be read leaves the log as helm leaves it.
            }
        }
    }

    /// <summary>
    /// The lines for the warnings in <paramref name="events"/> about <paramref name="workloads"/>, raised since
    /// <paramref name="since"/>, that <paramref name="said"/> does not hold yet; each is added to it.
    /// </summary>
    internal static IReadOnlyList<string> New(
        JsonObject? events,
        IReadOnlyList<(string Namespace, string Name)> workloads,
        DateTimeOffset since,
        HashSet<string> said)
    {
        List<string> lines = [];

        foreach (var item in (events?["items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (item["involvedObject"] is not JsonObject involved
                || involved["kind"]?.GetValue<string>() is not { } kind || !Workloads.Contains(kind)
                || involved["name"]?.GetValue<string>() is not { } name
                || item["reason"]?.GetValue<string>() is not { } reason
                || Raised(item) is not { } raised || raised < since)
            {
                continue;
            }

            var objectNamespace = involved["namespace"]?.GetValue<string>() ?? item["metadata"]?["namespace"]?.GetValue<string>();

            if (workloads.FirstOrDefault(workload =>
                    (objectNamespace is null || workload.Namespace == objectNamespace)
                    && (name == workload.Name || name.StartsWith(workload.Name + "-", StringComparison.Ordinal)))
                is not { Name: { } owner })
            {
                continue;
            }

            var message = (item["message"]?.GetValue<string>() ?? string.Empty).Trim();

            // Once per workload, reason and message: a ReplicaSet refused again every few seconds says the same thing,
            // and a pod's name changes with every try.
            if (said.Add($"{owner}\n{reason}\n{message}"))
                lines.Add($"Not starting: {owner} — {reason}: {message}");
        }

        return lines;
    }

    /// <summary>When the cluster last raised the event, by whichever time it recorded.</summary>
    private static DateTimeOffset? Raised(JsonObject item)
    {
        foreach (var field in new[] { "lastTimestamp", "eventTime", "firstTimestamp" })
        {
            if (item[field]?.GetValue<string>() is { Length: > 0 } text && DateTimeOffset.TryParse(text, out var at))
                return at;
        }

        return item["metadata"]?["creationTimestamp"]?.GetValue<string>() is { } created
               && DateTimeOffset.TryParse(created, out var made)
            ? made
            : null;
    }
}
