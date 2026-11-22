using System.Text.Json.Nodes;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// What a chart's drift check makes of one object (ADR005). It compares the object as applying its release's manifest
/// would leave it with the object as it is now. It finds each field the chart sets that no longer has the chart's
/// value, whoever changed it, as Argo CD's server-side diff finds it.
/// </summary>
/// <remarks>
/// <b>What is left out of both sides</b> before they are compared: the status, the server's own bookkeeping
/// (<c>managedFields</c>, <c>resourceVersion</c>, <c>generation</c>, <c>uid</c>, <c>creationTimestamp</c>) and the
/// annotations a tool or a controller writes on every object (kubectl's last applied configuration, a Deployment's
/// revision) — as Argo CD's defaults leave them out. A field that only another owner sets is the same on both sides,
/// since an apply leaves it.
/// <para>
/// <b>What a rule leaves out is shown and not counted.</b> Every field that the blueprint version says the chart does
/// not hold (<see cref="ObjectDriftIgnore"/>) is compared on neither side, but kept on both. Where it changed, it is
/// named with its rule, so a reader sees what moved and why it is not drift.
/// </para>
/// <para>
/// <b>A Secret's values are never kept.</b> Each key of its <c>data</c> and <c>stringData</c> reads
/// <see cref="SensitiveValue"/> on both sides, and <see cref="ChangedSensitiveValue"/> on the live side where it
/// changed. The change is found before the values are hidden.
/// </para>
/// <para>
/// Fields are named as JSON pointers, <c>/spec/replicas</c>, so a field the report names is written the same way in
/// the blueprint version's list of what to leave out.
/// </para>
/// </remarks>
internal static class KubernetesDriftReader
{
    public const string SensitiveValue = "(sensitive value)";

    public const string ChangedSensitiveValue = "(sensitive value, changed)";

    /// <summary>Server bookkeeping under <c>metadata</c>, which says nothing about what the object is.</summary>
    private static readonly string[] ServerMetadata =
        ["managedFields", "resourceVersion", "generation", "uid", "creationTimestamp", "selfLink"];

    /// <summary>Annotations a tool or a controller writes on every object it touches.</summary>
    private static readonly string[] WrittenAnnotations =
        ["kubectl.kubernetes.io/last-applied-configuration", "deployment.kubernetes.io/revision"];

    /// <summary>
    /// One object, compared. It is unchanged where nothing the chart sets differs, apart from what a rule leaves out.
    /// Otherwise it is drifted, and each field that differs is named. What a rule leaves out is shown either way, and
    /// is named with its rule where it changed.
    /// </summary>
    /// <param name="applied">The object as applying the release's manifest would leave it.</param>
    /// <param name="live">The object as it is now.</param>
    public static (DriftedResource? Drifted, UnchangedResource? Unchanged) Compare(
        KubernetesObject named, string address, JsonObject applied, JsonObject live, IReadOnlyList<ObjectDriftIgnore> ignores)
    {
        var covering = ignores.Where(ignore => ignore.Covers(named.Kind, named.Name)).ToList();
        var (before, after) = (Compared(applied), Compared(live));
        var fields = Differences(Counted(before, covering), Counted(after, covering));
        var leftOut = LeftOutOf(before, after, covering);

        if (fields.Count == 0)
        {
            var held = Masked(before, named, changed: []).Object;
            var (found, sensitive) = Masked(after, named, changed: []);
            return (null, new UnchangedResource(
                address, Kept(found), Sensitive(sensitive), named, leftOut.Count == 0 ? null : Kept(held),
                leftOut.Count == 0 ? null : leftOut));
        }

        var (beforeMasked, beforeSensitive) = Masked(before, named, changed: []);
        var (afterMasked, _) = Masked(after, named, changed: fields);

        return (new DriftedResource(
            address, DriftChange.Changed, fields, Kept(beforeMasked), Kept(afterMasked), Sensitive(beforeSensitive), named,
            leftOut.Count == 0 ? null : leftOut), null);
    }

    /// <summary>
    /// One object the release installs that no longer exists: all of it, as the release would apply it, where that is
    /// known.
    /// </summary>
    public static DriftedResource Gone(KubernetesObject named, string address, JsonObject? applied)
    {
        var (before, sensitive) = applied is null ? (null, []) : Masked(Compared(applied), named, changed: []);
        return new DriftedResource(address, DriftChange.Gone, [], Kept(before), null, Sensitive(sensitive), named);
    }

    /// <summary>One object marked as the release's that the release does not install: all of it, as found.</summary>
    public static DriftedResource Extra(KubernetesObject named, string address, JsonObject live)
    {
        var (after, sensitive) = Masked(Compared(live), named, changed: []);
        return new DriftedResource(address, DriftChange.Extra, [], null, Kept(after), Sensitive(sensitive), named);
    }

    /// <summary>
    /// One object that the release's manifest cannot be applied over as it is now, because a field that can no longer
    /// change differs. It comes with the fields the cluster named, and the object as found.
    /// </summary>
    public static DriftedResource Refused(KubernetesObject named, string address, IReadOnlyList<string> fields, JsonObject live)
    {
        var (after, sensitive) = Masked(Compared(live), named, changed: []);
        return new DriftedResource(address, DriftChange.Changed, fields, null, Kept(after), Sensitive(sensitive), named);
    }

    /// <summary>
    /// Writes onto <paramref name="node"/> the marks helm puts on every object it applies, whatever the chart says:
    /// the <c>app.kubernetes.io/managed-by: Helm</c> label, and the release's name and namespace as annotations. They
    /// are not in the release's manifest, so the object as helm left it has them only once they are put back.
    /// </summary>
    public static void StampHelmMarks(JsonObject node, string release, string releaseNamespace)
    {
        if (node["metadata"] is not JsonObject metadata)
            node["metadata"] = metadata = new JsonObject();

        if (metadata["labels"] is not JsonObject labels)
            metadata["labels"] = labels = new JsonObject();

        if (metadata["annotations"] is not JsonObject annotations)
            metadata["annotations"] = annotations = new JsonObject();

        labels["app.kubernetes.io/managed-by"] = "Helm";
        annotations["meta.helm.sh/release-name"] = release;
        annotations["meta.helm.sh/release-namespace"] = releaseNamespace;
    }

    /// <summary>
    /// How a reader names an object: <c>namespace/Kind/name</c>, or <c>Kind/name</c> for one in no namespace.
    /// </summary>
    public static string AddressOf(KubernetesObject named) =>
        named.Namespace is { } objectNamespace ? $"{objectNamespace}/{named.Kind}/{named.Name}" : $"{named.Kind}/{named.Name}";

    /// <summary>
    /// The paths of every field that differs between <paramref name="left"/> and <paramref name="right"/>, sorted: a
    /// field on one side only differs, and a list differs item by item.
    /// </summary>
    public static IReadOnlyList<string> Differences(JsonNode? left, JsonNode? right)
    {
        List<string> found = [];
        Walk(left, right, string.Empty, found);
        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// A copy of <paramref name="node"/> as it is shown and compared, without the fields that say nothing about the
    /// object.
    /// </summary>
    internal static JsonObject Compared(JsonObject node)
    {
        var copy = (JsonObject)node.DeepClone();
        copy.Remove("status");

        if (copy["metadata"] is JsonObject metadata)
        {
            foreach (var field in ServerMetadata)
                metadata.Remove(field);

            if (metadata["annotations"] is JsonObject annotations)
            {
                foreach (var written in WrittenAnnotations)
                    annotations.Remove(written);

                if (annotations.Count == 0)
                    metadata.Remove("annotations");
            }
        }

        return copy;
    }

    /// <summary>A copy of a side as it is counted, without what <paramref name="covering"/> leaves out.</summary>
    internal static JsonObject Counted(JsonObject side, IReadOnlyList<ObjectDriftIgnore> covering)
    {
        var copy = (JsonObject)side.DeepClone();

        foreach (var path in covering.SelectMany(ignore => ignore.Paths))
            LeaveOut(copy, path);

        return copy;
    }

    /// <summary>
    /// Each field that <paramref name="covering"/> leaves out and that is not the same on both sides, in path order,
    /// with its rule.
    /// </summary>
    internal static IReadOnlyList<LeftOutChange> LeftOutOf(JsonObject before, JsonObject after, IReadOnlyList<ObjectDriftIgnore> covering) =>
    [
        .. covering
            .SelectMany(ignore => ignore.Paths.Select(path => new LeftOutChange(path, ignore.Said)))
            .Where(change => !JsonNode.DeepEquals(At(before, change.Path), At(after, change.Path)))
            .DistinctBy(change => change.Path)
            .OrderBy(change => change.Path, StringComparer.Ordinal)
    ];

    /// <summary>The field at the JSON pointer <paramref name="pointer"/>; null where there is none.</summary>
    internal static JsonNode? At(JsonNode node, string pointer)
    {
        JsonNode? at = node;

        foreach (var step in Steps(pointer))
        {
            at = at switch
            {
                JsonObject members => members[step],
                JsonArray items when int.TryParse(step, out var index) && index >= 0 && index < items.Count => items[index],
                _ => null
            };

            if (at is null)
                return null;
        }

        return at;
    }

    private static string[] Steps(string pointer) =>
        [.. pointer.Split('/')[1..].Select(step => step.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal))];

    /// <summary>
    /// Takes the field at the JSON pointer <paramref name="pointer"/> out of <paramref name="node"/>, where there is
    /// one.
    /// </summary>
    internal static void LeaveOut(JsonNode node, string pointer)
    {
        var steps = Steps(pointer);

        if (steps.Length == 0)
            return;

        var parent = node;

        foreach (var step in steps[..^1])
        {
            parent = parent switch
            {
                JsonObject members => members[step],
                JsonArray items when int.TryParse(step, out var index) && index >= 0 && index < items.Count => items[index],
                _ => null
            };

            if (parent is null)
                return;
        }

        switch (parent)
        {
            case JsonObject members:
                members.Remove(steps[^1]);
                break;
            case JsonArray items when int.TryParse(steps[^1], out var index) && index >= 0 && index < items.Count:
                items.RemoveAt(index);
                break;
        }
    }

    private static void Walk(JsonNode? left, JsonNode? right, string path, List<string> found)
    {
        switch (left, right)
        {
            case (JsonObject leftMembers, JsonObject rightMembers):
                foreach (var key in leftMembers.Select(member => member.Key).Union(rightMembers.Select(member => member.Key)))
                    Walk(leftMembers[key], rightMembers[key], $"{path}/{Escaped(key)}", found);
                break;

            case (JsonArray leftItems, JsonArray rightItems):
                for (var index = 0; index < Math.Max(leftItems.Count, rightItems.Count); index++)
                {
                    Walk(
                        index < leftItems.Count ? leftItems[index] : null,
                        index < rightItems.Count ? rightItems[index] : null,
                        $"{path}/{index}",
                        found);
                }

                break;

            default:
                if (!JsonNode.DeepEquals(left, right))
                    found.Add(path.Length == 0 ? "/" : path);
                break;
        }
    }

    /// <summary>
    /// A Secret with each of its values hidden, and the paths of those values; any other object as it is.
    /// </summary>
    /// <param name="changed">
    /// The fields found changed. A value among them reads <see cref="ChangedSensitiveValue"/>.
    /// </param>
    internal static (JsonObject Object, IReadOnlyList<string> Sensitive) Masked(
        JsonObject node, KubernetesObject named, IReadOnlyCollection<string> changed)
    {
        if (named is not { Kind: "Secret", ApiVersion: "v1" or null })
            return (node, []);

        List<string> sensitive = [];

        foreach (var field in new[] { "data", "stringData" })
        {
            if (node[field] is not JsonObject values)
                continue;

            foreach (var key in values.Select(value => value.Key).ToList())
            {
                var path = $"/{field}/{Escaped(key)}";
                values[key] = changed.Contains(path) ? ChangedSensitiveValue : SensitiveValue;
                sensitive.Add(path);
            }
        }

        return (node, sensitive);
    }

    /// <summary>An object as a report keeps it; null where it is longer than a side may be.</summary>
    internal static string? Kept(JsonObject? node) =>
        node?.ToJsonString() is { } json && json.Length <= PlannedChangeList.MaxValues ? json : null;

    private static IReadOnlyList<string>? Sensitive(IReadOnlyList<string> sensitive) => sensitive.Count == 0 ? null : sensitive;

    private static string Escaped(string key) =>
        key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
