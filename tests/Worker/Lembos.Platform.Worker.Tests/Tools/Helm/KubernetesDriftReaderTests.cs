using System.Text.Json.Nodes;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// What a chart's drift check makes of one object: the object as applying its release would leave it against the
/// object as it stands, each field the chart sets that differs named as a JSON pointer.
/// </summary>
[TestClass]
public sealed class KubernetesDriftReaderTests
{
    private static readonly KubernetesObject Web = new("apps/v1", "Deployment", "shop", "web");

    private static JsonObject Deployment(int replicas, string resourceVersion = "1", int ready = 2) =>
        JsonNode.Parse($$"""
            {
              "apiVersion": "apps/v1", "kind": "Deployment",
              "metadata": {
                "name": "web", "namespace": "shop", "resourceVersion": "{{resourceVersion}}", "uid": "u-1",
                "generation": 4, "creationTimestamp": "2026-11-15T10:00:00Z",
                "managedFields": [{ "manager": "helm" }],
                "annotations": { "deployment.kubernetes.io/revision": "3" },
                "labels": { "app": "web" }
              },
              "spec": { "replicas": {{replicas}}, "template": { "spec": { "containers": [{ "name": "web", "image": "web:1" }] } } },
              "status": { "readyReplicas": {{ready}} }
            }
            """)!.AsObject();

    // Why: the server's bookkeeping and an object's status change on every read without anyone changing the object;
    // compared, every object would read drifted all the time.
    [TestMethod]
    public void AnObjectAsItsReleaseLeftIt_IsUnchanged_WhateverTheServerKeptOrReportsOfIt()
    {
        // Given / When
        var (drifted, unchanged) = KubernetesDriftReader.Compare(
            Web, "shop/Deployment/web", Deployment(2), Deployment(2, resourceVersion: "9", ready: 1), []);

        // Then
        Assert.IsNull(drifted);
        Assert.AreEqual("shop/Deployment/web", unchanged!.Address);
        Assert.AreEqual(Web, unchanged.Kubernetes);
        var held = JsonNode.Parse(unchanged.Values!)!;
        Assert.IsNull(held["status"]);
        Assert.IsNull(held["metadata"]!["managedFields"]);
        Assert.IsNull(held["metadata"]!["annotations"]);
        Assert.AreEqual("web", held["metadata"]!["labels"]!["app"]!.GetValue<string>());
    }

    // Why: a field the chart sets and something else changed is drift, named as a JSON pointer a blueprint can leave
    // out, with the whole object on both sides so the reader sees where it sits.
    [TestMethod]
    public void AFieldTheChartSets_ChangedOutsideIt_IsDrift_NamedAsAJsonPointer()
    {
        // Given
        var live = Deployment(3);
        live["spec"]!["template"]!["spec"]!["containers"]![0]!["image"] = "web:hotfix";

        // When
        var (drifted, unchanged) = KubernetesDriftReader.Compare(Web, "shop/Deployment/web", Deployment(2), live, []);

        // Then
        Assert.IsNull(unchanged);
        Assert.AreEqual(DriftChange.Changed, drifted!.Change);
        Assert.AreSequenceEqual(["/spec/replicas", "/spec/template/spec/containers/0/image"], drifted.Attributes.ToList());
        Assert.AreEqual(2, JsonNode.Parse(drifted.Before!)!["spec"]!["replicas"]!.GetValue<int>());
        Assert.AreEqual(3, JsonNode.Parse(drifted.After!)!["spec"]!["replicas"]!.GetValue<int>());
    }

    // Why: a field the blueprint version says is not the chart's — an autoscaler's replicas — is not counted, or the
    // check would report what the author meant something else to change, for every object of the kind. It is still shown
    // with its rule: dropped, a reader would see the object hold a value that matches neither side of anything.
    [TestMethod]
    public void AFieldTheBlueprintLeavesOut_IsShownAndNotCounted_ForTheKindAndTheObjectItNames()
    {
        // Given
        ObjectDriftIgnore[] ignores = [new("Deployment", null, ["/spec/replicas"])];

        // When
        var (drifted, unchanged) = KubernetesDriftReader.Compare(Web, "shop/Deployment/web", Deployment(2), Deployment(5), ignores);
        var other = KubernetesDriftReader.Compare(
            Web, "shop/Deployment/web", Deployment(2), Deployment(5), [new ObjectDriftIgnore("Deployment", "api", ["/spec/replicas"])]);

        // Then
        Assert.IsNull(drifted);
        Assert.AreEqual(5, JsonNode.Parse(unchanged!.Values!)!["spec"]!["replicas"]!.GetValue<int>());
        Assert.AreEqual(2, JsonNode.Parse(unchanged.Before!)!["spec"]!["replicas"]!.GetValue<int>());
        Assert.AreEqual(new LeftOutChange("/spec/replicas", "every Deployment"), unchanged.LeftOut!.Single());
        Assert.IsNotNull(other.Drifted);
        Assert.IsNull(other.Drifted.LeftOut);
    }

    // Why: a rule leaves out what it names and nothing else, so a change beside it is still drift, and the field it names
    // is named apart from what is counted, so the fingerprint that decides who is told is not moved by it.
    [TestMethod]
    public void BesideAFieldTheBlueprintLeavesOut_AnotherChange_IsStillDrift()
    {
        // Given
        var live = Deployment(5);
        live["spec"]!["template"]!["spec"]!["containers"]![0]!["image"] = "web:hotfix";

        // When
        var (drifted, _) = KubernetesDriftReader.Compare(
            Web, "shop/Deployment/web", Deployment(2), live, [new ObjectDriftIgnore("Deployment", "web", ["/spec/replicas"])]);

        // Then
        Assert.AreSequenceEqual(["/spec/template/spec/containers/0/image"], drifted!.Attributes.ToList());
        Assert.AreEqual(new LeftOutChange("/spec/replicas", "Deployment 'web'"), drifted.LeftOut!.Single());
        Assert.AreEqual(5, JsonNode.Parse(drifted.After!)!["spec"]!["replicas"]!.GetValue<int>());
    }

    // Why: a rule for a field that did not change says nothing about this check, and an object with nothing changed
    // carries no "before" side, so the report stays as short as it was.
    [TestMethod]
    public void ARuleForAFieldThatDidNotChange_LeavesTheObjectAsUnchanged()
    {
        // Given / When
        var (_, unchanged) = KubernetesDriftReader.Compare(
            Web, "shop/Deployment/web", Deployment(2), Deployment(2), [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])]);

        // Then
        Assert.IsNull(unchanged!.LeftOut);
        Assert.IsNull(unchanged.Before);
    }

    // Why: a Secret's values must never leave the worker. Its change is still found — compared before the values are put
    // out of sight — and said only as changed.
    [TestMethod]
    public void ASecretsValues_NeverLeaveTheWorker_ButAChangedOneIsSaidToHaveChanged()
    {
        // Given
        var secret = new KubernetesObject("v1", "Secret", "shop", "db");
        JsonObject Secret(string password) => JsonNode.Parse(
            $$"""{ "apiVersion": "v1", "kind": "Secret", "metadata": { "name": "db" }, "data": { "password": "{{password}}", "user": "YWRtaW4=" } }""")!.AsObject();

        // When
        var (drifted, _) = KubernetesDriftReader.Compare(secret, "shop/Secret/db", Secret("c2VjcmV0"), Secret("aGFja2Vk"), []);

        // Then
        Assert.AreSequenceEqual(["/data/password"], drifted!.Attributes.ToList());
        Assert.DoesNotContain("c2VjcmV0", drifted.Before!);
        Assert.DoesNotContain("aGFja2Vk", drifted.After!);
        Assert.DoesNotContain("YWRtaW4=", drifted.After!);
        Assert.AreEqual(KubernetesDriftReader.ChangedSensitiveValue, JsonNode.Parse(drifted.After!)!["data"]!["password"]!.GetValue<string>());
        Assert.AreEqual(KubernetesDriftReader.SensitiveValue, JsonNode.Parse(drifted.After!)!["data"]!["user"]!.GetValue<string>());
        Assert.AreSequenceEqual(["/data/password", "/data/user"], drifted.Sensitive!.ToList());
    }

    // Why: an object gone shows what the release would put back, and one extra shows what stands; each is told apart
    // from a changed one, since the fix differs: apply again, or remove what nothing installs.
    [TestMethod]
    public void AnObjectGone_AndOneExtra_AreToldApartFromAChangedOne()
    {
        // Given / When
        var gone = KubernetesDriftReader.Gone(Web, "shop/Deployment/web", Deployment(2));
        var extra = KubernetesDriftReader.Extra(Web with { Name = "stray" }, "shop/Deployment/stray", Deployment(1));

        // Then
        Assert.AreEqual(DriftChange.Gone, gone.Change);
        Assert.IsNotNull(gone.Before);
        Assert.IsNull(gone.After);
        Assert.AreEqual(DriftChange.Extra, extra.Change);
        Assert.IsNull(extra.Before);
        Assert.IsNotNull(extra.After);
    }

    // Why: helm writes its own marks on every object whatever the chart says — managed-by Helm, the release's name and
    // namespace. The stored manifest does not have them, so without them every object would read drifted on its label.
    [TestMethod]
    public void HelmsOwnMarks_AreOnTheObjectAsHelmLeftIt()
    {
        // Given
        var applied = JsonNode.Parse("""{ "metadata": { "labels": { "app.kubernetes.io/managed-by": "lembos" } } }""")!.AsObject();

        // When
        KubernetesDriftReader.StampHelmMarks(applied, "web", "shop");

        // Then
        Assert.AreEqual("Helm", applied["metadata"]!["labels"]!["app.kubernetes.io/managed-by"]!.GetValue<string>());
        Assert.AreEqual("web", applied["metadata"]!["annotations"]!["meta.helm.sh/release-name"]!.GetValue<string>());
        Assert.AreEqual("shop", applied["metadata"]!["annotations"]!["meta.helm.sh/release-namespace"]!.GetValue<string>());
    }

    // Why: the dry run applies each object as helm wrote it. A blank line inside a ConfigMap's file is part of its value;
    // dropped, the check would report the file changed every time.
    [TestMethod]
    public void TheReleasesObjects_AreKeptAsWritten_AndACommentOnlyDocumentIsLeftOut()
    {
        // Given
        const string manifest = """
            ---
            # Source: web/templates/notes.txt
            ---
            # Source: web/templates/configmap.yaml
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: settings
            data:
              app.ini: |
                [server]

                port = 80
            """;

        // When
        var documents = ManifestFingerprintResolver.Documents(manifest, "shop");

        // Then
        Assert.HasCount(1, documents);
        Assert.Contains("[server]\n\n    port = 80", documents[0].Text);
        Assert.AreEqual(new KubernetesObject("v1", "ConfigMap", "shop", "settings"), documents[0].Named);
    }
}
