using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using YamlDotNet.RepresentationModel;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// An instance's marks stamped on every object a chart renders, as Helm's post-renderer (ADR012): what the release
/// records and what the cluster holds both carry them, and nothing else about a render changes.
/// </summary>
[TestClass]
public class HelmPostRendererTests
{
    private static readonly InstanceMark Mark = new(Guid.Parse("01a1e8fd-37cf-7dfb-9129-a2f2dd2f2c95"), "component");

    private const string Rendered = """
        ---
        # Source: web-service/templates/service.yaml
        apiVersion: v1
        kind: Service
        metadata:
          name: cart-service
          labels:
            app.kubernetes.io/name: cart-service
        spec:
          selector:
            app.kubernetes.io/name: cart-service
          ports:
            - port: 80
              targetPort: "8080"
        ---
        # Source: web-service/templates/deployment.yaml
        apiVersion: apps/v1
        kind: Deployment
        metadata:
          name: cart-service
        spec:
          selector:
            matchLabels:
              app.kubernetes.io/name: cart-service
          template:
            metadata:
              labels:
                app.kubernetes.io/name: cart-service
            spec:
              containers:
                - name: app
                  image: ghcr.io/lembosproj/northwind/apps/cart-service@sha256:c2cff00b59d5489b950f272e4ac0abe3c83ff916e8cddba2c732c3f5f1c8f137
                  args:
                    - |
                      line one
                      line two
        """;

    private static List<YamlMappingNode> Objects(string manifest)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(manifest));
        return [.. stream.Documents.Select(document => (YamlMappingNode)document.RootNode)];
    }

    private static YamlNode At(YamlNode node, params string[] path) =>
        path.Aggregate(node, (current, key) => ((YamlMappingNode)current).Children[new YamlScalarNode(key)]);

    private static string? Text(YamlNode node, params string[] path) => ((YamlScalarNode)At(node, path)).Value;

    // Why: the reason for the row. Every object the release installs carries the instance and its type, an object
    // without labels of its own too, so a controller selects what Lembos installed with a label selector.
    [TestMethod]
    public void EveryObject_CarriesTheInstanceAndItsType()
    {
        // When
        var stamped = Objects(HelmPostRenderer.Stamp(Rendered, Mark.Labels));

        // Then
        Assert.HasCount(2, stamped);

        foreach (var stampedObject in stamped)
        {
            Assert.AreEqual(Mark.InstanceId.ToString(), Text(stampedObject, "metadata", "labels", InstanceMark.InstanceLabel));
            Assert.AreEqual("component", Text(stampedObject, "metadata", "labels", InstanceMark.TypeLabel));
        }

        Assert.AreEqual("cart-service", Text(stamped[0], "metadata", "labels", "app.kubernetes.io/name"));
    }

    // Why: a selector cannot change once its object is made, and a pod template that changed would restart every
    // workload the first time the marks appeared.
    [TestMethod]
    public void NeitherASelectorNorAPodTemplate_IsTouched()
    {
        // When
        var deployment = Objects(HelmPostRenderer.Stamp(Rendered, Mark.Labels))[1];

        // Then
        Assert.HasCount(1, ((YamlMappingNode)At(deployment, "spec", "selector", "matchLabels")).Children);
        Assert.HasCount(1, ((YamlMappingNode)At(deployment, "spec", "template", "metadata", "labels")).Children);
    }

    // Why: helm's own comment names each object's template, a quoted number stays a string, a long image reference is
    // one line, and a block of text keeps its lines. A render that changed any of them would install something else.
    [TestMethod]
    public void TheRenderIsOtherwiseAsHelmWroteIt()
    {
        // When
        var stamped = HelmPostRenderer.Stamp(Rendered, Mark.Labels);

        // Then
        StringAssert.Contains(stamped, "# Source: web-service/templates/service.yaml");
        StringAssert.Contains(stamped, "targetPort: \"8080\"");
        StringAssert.Contains(stamped, "image: ghcr.io/lembosproj/northwind/apps/cart-service@sha256:c2cff00b59d5489b950f272e4ac0abe3c83ff916e8cddba2c732c3f5f1c8f137\n");
        Assert.AreEqual("line one\nline two\n", ((YamlScalarNode)((YamlSequenceNode)At(Objects(stamped)[1], "spec", "template", "spec", "containers"))
            .Children[0]["args"].AllNodes.OfType<YamlScalarNode>().Single()).Value);
        Assert.AreEqual(stamped, HelmPostRenderer.Stamp(stamped, Mark.Labels), "Stamping twice changes nothing.");
    }

    // Why: a List renders its objects as items, and an item without its marks would be one nothing could find.
    [TestMethod]
    public void AListsItems_AreEachMarked()
    {
        // Given
        const string list = """
            apiVersion: v1
            kind: ConfigMapList
            items:
              - apiVersion: v1
                kind: ConfigMap
                metadata:
                  name: one
            """;

        // When
        var stamped = Objects(HelmPostRenderer.Stamp(list, Mark.Labels)).Single();

        // Then
        var item = ((YamlSequenceNode)At(stamped, "items")).Children.Single();
        Assert.AreEqual("component", Text(item, "metadata", "labels", InstanceMark.TypeLabel));
    }

    // Why: helm installs what the post-renderer writes; one that failed quietly would install nothing marked.
    [TestMethod]
    public void AnArgumentThatIsNoLabel_FailsTheRender()
    {
        // Given
        using var output = new StringWriter();
        using var error = new StringWriter();

        // When
        var exit = HelmPostRenderer.Run(["lembos.dev/instance"], new StringReader(Rendered), output, error);

        // Then
        Assert.AreEqual(1, exit);
        Assert.AreEqual(string.Empty, output.ToString());
        StringAssert.Contains(error.ToString(), "is not a label");
    }

    // Why: helm 4 runs a post-renderer only as a plugin, so the plugin starts the Worker with what helm 3 is passed.
    [TestMethod]
    public void Helm4sPlugin_StartsTheWorkerWithTheMarks()
    {
        // When
        var plugin = HelmPostRenderer.PluginFile(["/app/Lembos.Platform.Worker"], Mark);

        // Then
        var parsed = Objects(plugin).Single();
        Assert.AreEqual("postrenderer/v1", Text(parsed, "type"));
        Assert.AreEqual(HelmPostRenderer.PluginName, Text(parsed, "name"));
        var command = (YamlMappingNode)((YamlSequenceNode)At(parsed, "runtimeConfig", "platformCommand")).Children.Single();
        Assert.AreEqual("/app/Lembos.Platform.Worker", Text(command, "command"));
        CollectionAssert.AreEqual(
            new[] { HelmPostRenderer.Command, $"lembos.dev/instance={Mark.InstanceId}", "lembos.dev/instance-type=component" },
            ((YamlSequenceNode)At(command, "args")).Children.Cast<YamlScalarNode>().Select(argument => argument.Value).ToArray());
    }

    // Why: helm 3 is pointed at an executable, helm 4 only at a plugin by name. Each refuses the other's form, so the
    // flags follow the version a blueprint pins.
    [TestMethod]
    public void ThePostRenderFlags_FollowTheHelmVersion()
    {
        // Given
        IReadOnlyList<string> worker = ["/app/Lembos.Platform.Worker"];

        // When
        var helm3 = HelmCli.PostRenderFlagsFor("3.16.2", worker, Mark);
        var helm4 = HelmCli.PostRenderFlagsFor("v4.0.4", worker, Mark);

        // Then
        CollectionAssert.AreEqual(
            new[]
            {
                "--post-renderer", "/app/Lembos.Platform.Worker",
                "--post-renderer-args", HelmPostRenderer.Command,
                "--post-renderer-args", $"lembos.dev/instance={Mark.InstanceId}",
                "--post-renderer-args", "lembos.dev/instance-type=component"
            },
            helm3.ToArray());
        CollectionAssert.AreEqual(new[] { "--post-renderer", HelmPostRenderer.PluginName }, helm4.ToArray());
    }

    // Why: an object marked as this instance's that the release does not install is an extra one, as is one carrying
    // helm's marks for the release — the second for a release installed before the marks.
    [TestMethod]
    [DataRow(true, false, true)]
    [DataRow(false, true, true)]
    [DataRow(false, false, false)]
    public void AnObject_IsTheReleases_ByTheInstancesLabelOrHelmsMarks(bool labelled, bool annotated, bool expected)
    {
        // Given
        var metadata = new System.Text.Json.Nodes.JsonObject
        {
            ["labels"] = new System.Text.Json.Nodes.JsonObject
            {
                [InstanceMark.InstanceLabel] = labelled ? Mark.InstanceId.ToString() : Guid.CreateVersion7().ToString()
            },
            ["annotations"] = new System.Text.Json.Nodes.JsonObject
            {
                ["meta.helm.sh/release-name"] = annotated ? "cart-service" : "another",
                ["meta.helm.sh/release-namespace"] = "checkout"
            }
        };

        // When / Then
        Assert.AreEqual(expected, KubernetesDriftCheck.IsTheReleases(metadata, "cart-service", "checkout", Mark));
    }
}
