using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// The fingerprint a chart's diff is matched by: the plan half records it, and the apply half upgrades only when the
/// diff made again has the same one (ADR012).
/// </summary>
/// <remarks>
/// It has to change exactly when what would be installed changes. One that changed for nothing would refuse every
/// upgrade; one that missed a change would install something nobody approved.
/// </remarks>
[TestClass]
public sealed class ManifestFingerprintResolverTests
{
    private const string Service = "---\n# Source: shop/templates/service.yaml\napiVersion: v1\nkind: Service\nmetadata:\n  name: checkout\nspec:\n  port: 80";
    private const string Deployment = "---\n# Source: shop/templates/deployment.yaml\napiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: checkout\n  labels:\n    name: shop\nspec:\n  replicas: 2";
    private const string ConfigMap = "---\n# Source: shop/templates/config.yaml\napiVersion: v1\nkind: ConfigMap\nmetadata:\n  name: checkout\ndata:\n  mode: live";

    private static string Manifest(params string[] objects) => string.Join('\n', objects);

    // Why: helm renders objects in an order of its own, which another render of the same chart need not keep.
    [TestMethod]
    public void TheOrderTheObjectsAreRenderedIn_DoesNotChangeIt()
    {
        var installed = Manifest(Service);
        var one = ManifestFingerprintResolver.Of(installed, Manifest(Service, Deployment, ConfigMap));
        var other = ManifestFingerprintResolver.Of(installed, Manifest(ConfigMap, Service, Deployment));

        Assert.AreEqual(one.Fingerprint, other.Fingerprint);
        CollectionAssert.AreEqual(one.Changes.ToList(), other.Changes.ToList());
    }

    // Why: a manifest read back from a cluster or rendered on another machine may end its lines and objects
    // differently; that is not a different change.
    [TestMethod]
    public void LineEndingsAndTrailingSpaces_DoNotChangeIt()
    {
        var rendered = Manifest(Service, Deployment);
        var crlf = rendered.Replace("\n", "   \r\n", StringComparison.Ordinal) + "\r\n";

        Assert.AreEqual(
            ManifestFingerprintResolver.Of(string.Empty, rendered).Fingerprint,
            ManifestFingerprintResolver.Of(string.Empty, crlf).Fingerprint);
    }

    // Why: an object that is the same on both sides changes nothing. A chart that adds one unchanged object to both
    // sides — a release upgraded with it by hand — is still the approved change.
    [TestMethod]
    public void ObjectsTheSameOnBothSides_DoNotChangeIt()
    {
        var changed = Deployment.Replace("replicas: 2", "replicas: 3", StringComparison.Ordinal);

        Assert.AreEqual(
            ManifestFingerprintResolver.Of(Manifest(Deployment), Manifest(changed)).Fingerprint,
            ManifestFingerprintResolver.Of(Manifest(Service, Deployment), Manifest(changed, Service)).Fingerprint);
    }

    // Why: what changes in an object is what was approved: three replicas approved is not four.
    [TestMethod]
    public void AChangedObject_ChangesIt_AndCountsOnce()
    {
        var installed = Manifest(Service, Deployment);
        var three = ManifestFingerprintResolver.Of(
            installed, Manifest(Service, Deployment.Replace("replicas: 2", "replicas: 3", StringComparison.Ordinal)));
        var four = ManifestFingerprintResolver.Of(
            installed, Manifest(Service, Deployment.Replace("replicas: 2", "replicas: 4", StringComparison.Ordinal)));

        Assert.AreNotEqual(three.Fingerprint, four.Fingerprint);
        Assert.AreEqual(1, three.ObjectsChanged, "The deployment changed: removed as it was and added as it will be, once.");
    }

    // Why: a first install adds every object, and a chart that drops objects removes them; each is counted, and
    // objects of different kinds are different objects though they share a name.
    [TestMethod]
    public void EveryObjectAddedOrRemoved_IsCounted()
    {
        Assert.AreEqual(
            3, ManifestFingerprintResolver.Of(string.Empty, Manifest(Service, Deployment, ConfigMap)).ObjectsChanged);
        Assert.AreEqual(
            3, ManifestFingerprintResolver.Of(Manifest(Service, ConfigMap), Manifest(Deployment)).ObjectsChanged);
    }

    // Why: the fingerprint follows the diff a person approved. Two manifests the diff finds the same differ by
    // nothing, even where helm split them into documents differently.
    [TestMethod]
    public void NoDifference_CountsNothing_WhereverHelmPutItsSeparators()
    {
        var installed = "---\napiVersion: v1\nkind: Service   \n\n---\nmetadata:\n  name: checkout\n";
        var rendered = "apiVersion: v1\nkind: Service\nmetadata:\n  name: checkout";

        var same = ManifestFingerprintResolver.Of(installed, rendered);
        Assert.AreEqual((0, ManifestFingerprintResolver.None), (same.ObjectsChanged, same.Fingerprint));
        Assert.IsEmpty(same.Changes);
        Assert.AreNotEqual(
            ManifestFingerprintResolver.None, ManifestFingerprintResolver.Of(string.Empty, rendered).Fingerprint);
    }

    // Why: a reader compares a preview with its update object by object. Named only as a count, two diffs that change
    // different objects would read the same.
    [TestMethod]
    public void EachObject_IsNamedWithWhatInstallingDoesToIt_SortedByName()
    {
        var installed = Manifest(Service, Deployment);
        var rendered = Manifest(Deployment.Replace("replicas: 2", "replicas: 3", StringComparison.Ordinal), ConfigMap);

        var changes = ManifestFingerprintResolver.Of(installed, rendered).Changes;

        CollectionAssert.AreEqual(
            new List<PlannedChange>
            {
                new("ConfigMap/checkout", ChangeAction.Create, new KubernetesObject("v1", "ConfigMap", null, "checkout")),
                new("Deployment/checkout", ChangeAction.Update, new KubernetesObject("apps/v1", "Deployment", null, "checkout")),
                new("Service/checkout", ChangeAction.Delete, new KubernetesObject("v1", "Service", null, "checkout"))
            },
            changes.ToList());
    }

    [TestMethod]
    public void AnObjectInANamespace_IsNamedWithIt()
    {
        var namespaced = Service.Replace("  name: checkout", "  name: checkout\n  namespace: shop", StringComparison.Ordinal);

        var changes = ManifestFingerprintResolver.Of(string.Empty, Manifest(namespaced)).Changes;

        Assert.AreEqual(
            new PlannedChange("shop/Service/checkout", ChangeAction.Create, new KubernetesObject("v1", "Service", "shop", "checkout")),
            changes.Single());
    }

    // Why: a reader finds an object in the cluster by its kind, API version, namespace and name; an upgrade that moved an
    // object to another API version is read with the one it now has.
    // Why: helm installs an object that names no namespace into the release's. Named without it, a reader looking in the
    // cluster would not know where to look; a kind that lives in no namespace stays without one.
    [TestMethod]
    public void AnObjectThatNamesNoNamespace_IsNamedInTheReleases_UnlessItsKindLivesInNone()
    {
        const string role = "---\napiVersion: rbac.authorization.k8s.io/v1\nkind: ClusterRole\nmetadata:\n  name: reader";

        var changes = ManifestFingerprintResolver.Of(string.Empty, Manifest(Service, role), releaseNamespace: "sandbox").Changes;

        Assert.AreSequenceEqual(
            ["ClusterRole/reader", "sandbox/Service/checkout"],
            [.. changes.Select(change => change.Address)]);
        Assert.AreEqual("sandbox", changes.Single(change => change.Kubernetes!.Kind == "Service").Kubernetes!.Namespace);
        Assert.IsNull(changes.Single(change => change.Kubernetes!.Kind == "ClusterRole").Kubernetes!.Namespace);
    }

    [TestMethod]
    public void AnUpdatedObject_IsNamedWithTheApiVersionItIsRenderedWith()
    {
        var installed = Manifest(Deployment.Replace("apps/v1", "apps/v1beta2", StringComparison.Ordinal));

        var changes = ManifestFingerprintResolver.Of(installed, Manifest(Deployment)).Changes;

        Assert.AreEqual(new KubernetesObject("apps/v1", "Deployment", null, "checkout"), changes.Single().Kubernetes);
    }
}
