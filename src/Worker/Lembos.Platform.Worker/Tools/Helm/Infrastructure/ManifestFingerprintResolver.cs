using System.Security.Cryptography;
using System.Text;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// How many Kubernetes objects differ between what a release holds and what a chart renders, and one digest of the
/// difference. An instance step group's apply half compares again and upgrades only when it has the approved diff's
/// fingerprint (ADR012).
/// </summary>
/// <remarks>
/// <b>The one definition</b>: the plan half records it on the diff step, and the apply half sends it to the
/// Orchestrator, which compares the two. Worked out any other way in either half, every upgrade would be refused.
/// <para>
/// <b>Object by object.</b> Each manifest is split into its objects at the <c>---</c> lines between YAML documents,
/// and each object's lines are read as <see cref="ManifestDiffResolver"/> reads them: line feeds only, no trailing
/// spaces, no blank lines. An object on one side only is part of the difference. An object on both sides is not. The
/// difference is the list of those objects, each marked as removed or added, sorted, so the order helm renders them
/// in does not matter.
/// </para>
/// <para>
/// Two manifests the diff finds the same have no difference, even where helm split them into documents differently:
/// what is matched is what a person approved.
/// </para>
/// </remarks>
internal static class ManifestFingerprintResolver
{
    /// <summary>The fingerprint of no difference at all.</summary>
    public static readonly string None = Digest(string.Empty);

    /// <param name="before">What the release holds; empty where nothing is installed.</param>
    /// <param name="after">What the chart renders.</param>
    /// <param name="releaseNamespace">
    /// The namespace the release is installed in, where helm puts an object that names none; null leaves such an object
    /// named without one.
    /// </param>
    /// <returns>
    /// How many objects differ, the fingerprint, and each object named with what installing does to it: added where it
    /// is only rendered, removed where it is only installed, and updated where both name it but differ. Last, how many
    /// more objects change than that list names.
    /// </returns>
    public static (int ObjectsChanged, string Fingerprint, IReadOnlyList<PlannedChange> Changes, int Omitted) Of(
        string before, string after, string? releaseNamespace = null)
    {
        if (ManifestDiffResolver.Lines(before).SequenceEqual(ManifestDiffResolver.Lines(after), StringComparer.Ordinal))
            return (0, None, [], 0);

        var (left, right) = (Objects(before), Objects(after));
        var removed = left.Except(right, StringComparer.Ordinal).ToList();
        var added = right.Except(left, StringComparer.Ordinal).ToList();

        var difference = removed
            .Select(manifestObject => $"-\n{manifestObject}")
            .Concat(added.Select(manifestObject => $"+\n{manifestObject}"))
            .Order(StringComparer.Ordinal);

        var objectsChanged = removed.Concat(added).Select(Identity).Distinct(StringComparer.Ordinal).Count();

        var gone = removed.Select(manifestObject => Address(manifestObject, releaseNamespace)).ToHashSet(StringComparer.Ordinal);
        var come = added.Select(manifestObject => Address(manifestObject, releaseNamespace)).ToHashSet(StringComparer.Ordinal);

        // What names each object, from what is rendered where it still is, so an update shows its new API version.
        var objects = new Dictionary<string, KubernetesObject?>(StringComparer.Ordinal);
        foreach (var manifestObject in removed.Concat(added))
            objects[Address(manifestObject, releaseNamespace)] = ObjectOf(manifestObject, releaseNamespace);

        var (listed, omitted) = PlannedChange.Bounded(gone.Union(come, StringComparer.Ordinal).Select(address => new PlannedChange(
            address,
            (gone.Contains(address), come.Contains(address)) switch
            {
                (true, true) => ChangeAction.Update,
                (true, false) => ChangeAction.Delete,
                _ => ChangeAction.Create
            },
            objects[address])));

        return (objectsChanged, Digest(string.Join("\n---\n", difference)), listed, omitted);
    }

    /// <summary>
    /// How a reader names an object: <c>namespace/Kind/name</c>, or <c>Kind/name</c> where it lives in no namespace. An
    /// object that names no kind or name is named by a short digest of its text, so two such objects stay apart.
    /// </summary>
    private static string Address(string manifestObject, string? releaseNamespace) =>
        ObjectOf(manifestObject, releaseNamespace) is { } named
            ? named.Namespace is { } objectNamespace ? $"{objectNamespace}/{named.Kind}/{named.Name}" : $"{named.Kind}/{named.Name}"
            : $"an object with no name ({Digest(manifestObject)[..8]})";

    private static string Digest(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// A manifest's objects, each as helm wrote it, with what names it: the text a drift check applies as a dry run.
    /// A document that holds nothing but comments, or names no kind or name, is left out.
    /// </summary>
    /// <remarks>
    /// Kept as written, unlike <see cref="Objects"/>: a blank line inside a block of text — a ConfigMap's file — is
    /// part of the object's value.
    /// </remarks>
    internal static IReadOnlyList<(string Text, KubernetesObject Named)> Documents(string manifest, string? releaseNamespace)
    {
        List<(string, KubernetesObject)> documents = [];
        List<string> lines = [];

        foreach (var line in manifest.Split('\n'))
        {
            if (line.TrimEnd() == "---")
                Close(closedBySeparator: true);
            else
                lines.Add(line);
        }

        Close(closedBySeparator: false);

        return documents;

        // The line break before a separator ends the document's last line. Dropped, a block scalar there (`|`) would
        // lose its final newline, and a drift check would report the object changed when it is not.
        void Close(bool closedBySeparator)
        {
            var text = string.Join('\n', lines) + (closedBySeparator && lines.Count > 0 ? "\n" : string.Empty);

            if (ObjectOf(text, releaseNamespace) is { } named)
                documents.Add((text, named));

            lines.Clear();
        }
    }

    /// <summary>A manifest's objects, each as its lines without blank lines and trailing spaces.</summary>
    private static List<string> Objects(string manifest)
    {
        List<string> objects = [];
        List<string> lines = [];

        foreach (var line in manifest.Split('\n').Select(line => line.TrimEnd()))
        {
            if (line == "---")
                Close();
            else if (line.Length > 0)
                lines.Add(line);
        }

        Close();

        return objects;

        void Close()
        {
            if (lines.Count > 0)
                objects.Add(string.Join('\n', lines));

            lines.Clear();
        }
    }

    /// <summary>
    /// What names an object: its kind, namespace and name, so an object that changed counts once, though it is both
    /// removed and added. Where it names none, the object's own text.
    /// </summary>
    private static string Identity(string manifestObject) =>
        Named(manifestObject) is var (_, kind, objectNamespace, name) && kind is not null && name is not null
            ? $"{kind}/{objectNamespace}/{name}"
            : manifestObject;

    /// <summary>
    /// What names an object, for a reader: null for one that names no kind or name. One that names no namespace is in
    /// the release's namespace, where helm installs it, unless its kind lives in no namespace.
    /// </summary>
    /// <remarks>
    /// Only the cluster knows which kinds live in no namespace. The built-in ones are listed here. A custom resource
    /// whose definition puts it in no namespace reads as one in the release's namespace.
    /// </remarks>
    internal static KubernetesObject? ObjectOf(string manifestObject, string? releaseNamespace) =>
        Named(manifestObject) is var (apiVersion, kind, objectNamespace, name) && kind is not null && name is not null
            ? new KubernetesObject(
                apiVersion,
                kind,
                objectNamespace is { Length: > 0 } ? objectNamespace
                : ClusterWideKinds.Contains(kind) || releaseNamespace is not { Length: > 0 } ? null
                : releaseNamespace,
                name)
            : null;

    /// <summary>The built-in kinds that live in no namespace.</summary>
    private static readonly HashSet<string> ClusterWideKinds = new(StringComparer.Ordinal)
    {
        "APIService", "CertificateSigningRequest", "ClusterRole", "ClusterRoleBinding", "ComponentStatus", "CSIDriver",
        "CSINode", "CustomResourceDefinition", "FlowSchema", "IngressClass", "MutatingWebhookConfiguration", "Namespace",
        "Node", "PersistentVolume", "PriorityClass", "PriorityLevelConfiguration", "RuntimeClass", "StorageClass",
        "ValidatingAdmissionPolicy", "ValidatingAdmissionPolicyBinding", "ValidatingWebhookConfiguration",
        "VolumeAttachment"
    };

    /// <summary>
    /// The API version, kind, namespace and name that an object's top-level fields and metadata give, each null where
    /// it is absent.
    /// </summary>
    private static (string? ApiVersion, string? Kind, string? Namespace, string? Name) Named(string manifestObject)
    {
        string? apiVersion = null, kind = null, name = null, objectNamespace = null;
        int? metadataIndent = null;
        var inMetadata = false;

        foreach (var line in manifestObject.Split('\n'))
        {
            var indent = line.Length - line.TrimStart().Length;

            if (indent == 0)
            {
                inMetadata = line == "metadata:";

                if (line.StartsWith("kind:", StringComparison.Ordinal))
                    kind = Value(line["kind:".Length..]);
                else if (line.StartsWith("apiVersion:", StringComparison.Ordinal))
                    apiVersion = Value(line["apiVersion:".Length..]);

                continue;
            }

            if (!inMetadata)
                continue;

            // The first line under metadata sets how deep its own fields are; deeper lines are labels and the like.
            metadataIndent ??= indent;

            if (indent != metadataIndent)
                continue;

            var field = line[indent..];

            if (field.StartsWith("name:", StringComparison.Ordinal))
                name = Value(field["name:".Length..]);
            else if (field.StartsWith("namespace:", StringComparison.Ordinal))
                objectNamespace = Value(field["namespace:".Length..]);
        }

        return (apiVersion, kind, objectNamespace, name);
    }

    private static string Value(string written) => written.Trim().Trim('"', '\'');
}
