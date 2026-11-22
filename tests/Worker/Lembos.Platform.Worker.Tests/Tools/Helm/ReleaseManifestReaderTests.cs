using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// What a chart's deployment left standing, read from its release's manifest: each object as helm wrote it, as JSON.
/// </summary>
[TestClass]
public sealed class ReleaseManifestReaderTests
{
    private const string Manifest = """
        ---
        # Source: web/templates/service.yaml
        apiVersion: v1
        kind: Service
        metadata:
          name: web
        spec:
          ports:
            - port: 80
              targetPort: "http"
        ---
        # Source: web/templates/secret.yaml
        apiVersion: v1
        kind: Secret
        metadata:
          name: web-token
          namespace: shop
        data:
          token: czNjcmV0
        ---
        apiVersion: apiextensions.k8s.io/v1
        kind: CustomResourceDefinition
        metadata:
          name: widgets.example.com
        status:
          acceptedNames: {}
        """;

    // Why: What stands names each object as a drift check does, so the two read alike, and shows it as YAML reads it: a
    // quoted "http" stays a string, a port stays a number.
    [TestMethod]
    public void EachObject_IsNamedAsADriftCheckNamesIt_WithWhatItHoldsAsJson()
    {
        // When
        var (listed, omitted) = ReleaseManifestReader.Standing(Manifest, "shop");

        // Then
        Assert.AreEqual(0, omitted);
        Assert.AreSequenceEqual(
            ["CustomResourceDefinition/widgets.example.com", "shop/Secret/web-token", "shop/Service/web"],
            listed.Select(resource => resource.Address).ToList());

        var service = listed.Single(resource => resource.Address == "shop/Service/web");
        Assert.AreEqual(
            """{"apiVersion":"v1","kind":"Service","metadata":{"name":"web"},"spec":{"ports":[{"port":80,"targetPort":"http"}]}}""",
            service.Values);
        Assert.AreEqual("Service", service.Kubernetes!.Kind);
        Assert.AreEqual("shop", service.Kubernetes.Namespace);
    }

    // Why: a block scalar's final newline is part of its value. Lost at the separator after it, a drift check reported
    // a ConfigMap that nothing had touched as changed outside Lembos (found on AKS with platform/redis-instance).
    [TestMethod]
    public void ABlockScalarBeforeASeparator_KeepsItsFinalNewline()
    {
        // Given
        const string manifest = """
            ---
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: cache-config
            data:
              redis-additional.conf: |
                maxmemory-policy allkeys-lru
            ---
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: last
            data:
              file.conf: |
                last-line

            """;

        // When
        var listed = ReleaseManifestReader.Standing(manifest, "shop").Listed;

        // Then
        Assert.Contains(
            """maxmemory-policy allkeys-lru\n""",
            listed.Single(resource => resource.Address == "shop/ConfigMap/cache-config").Values!);
        Assert.Contains("""last-line\n""", listed.Single(resource => resource.Address == "shop/ConfigMap/last").Values!);
    }

    // Why: a Secret's values are never kept, or everyone who reads the instance would see them; the paths say which were
    // put out of sight.
    [TestMethod]
    public void ASecretsValues_AreNeverKept()
    {
        // When
        var secret = ReleaseManifestReader.Standing(Manifest, "shop").Listed
            .Single(resource => resource.Address == "shop/Secret/web-token");

        // Then
        Assert.DoesNotContain("czNjcmV0", secret.Values!);
        Assert.Contains("(sensitive value)", secret.Values!);
        Assert.AreSequenceEqual(["/data/token"], secret.Sensitive!.ToList());
    }

    // Why: a status is the cluster's account of an object at one moment. One a chart writes says nothing about what
    // stands, so it is not kept, as the drift check leaves it out.
    [TestMethod]
    public void AStatusAChartWrites_IsNotKept()
    {
        var definition = ReleaseManifestReader.Standing(Manifest, "shop").Listed
            .Single(resource => resource.Kubernetes!.Kind == "CustomResourceDefinition");

        Assert.DoesNotContain("status", definition.Values!);
        Assert.IsNull(definition.Kubernetes!.Namespace);
    }
}
