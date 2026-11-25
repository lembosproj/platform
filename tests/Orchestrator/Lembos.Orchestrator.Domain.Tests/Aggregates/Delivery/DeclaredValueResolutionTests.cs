using System.Text.Json.Nodes;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// What a blueprint's inputs answer themselves, resolved for a run.
/// </summary>
/// <remarks>
/// <c>ValueVocabulary</c> refuses an unknown name when an input is written; these are the other
/// half of that promise — a name the platform accepted when it was written has to be answerable at run time. They used
/// to test the Worker's own copy of this resolver, which is gone: the Orchestrator answers the vocabulary it
/// defines, and the Worker asks for the answer.
/// </remarks>
[TestClass]
public class DeclaredValueResolutionTests
{
    private static ResolutionContext Context(
        SubjectIdentity? subject = null,
        ArtifactIdentity? artifact = null,
        string? specVersion = null) =>
        new()
        {
            Subject = subject,
            Environment = new EnvironmentIdentity("prod", "northwind", "northwind/prod", "Production", "prod"),
            SlotName = "eu-west",
            SlotDimensions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["region"] = "eu-west-1",
                ["country"] = "ie"
            },
            Target = new TargetIdentity("aws/nonproduction", "aws", "Kubernetes", true),
            SpecVersionTag = specVersion,
            Artifact = artifact,
            EnvironmentOutputs = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["clusterName"] = "\"northwind-prod\"",
                ["nodeCount"] = "3"
            }
        };

    private static readonly SubjectIdentity Checkout = new("checkout", "northwind", "northwind/checkout", IsResource: false);

    private static IReadOnlyCollection<InputDefinition> Schema(params InputDeclaration[] inputs) =>
        Declare.Inputs(inputs);

    private static InputDeclaration Ref(string name, string reference) => Declare.Reads(name, reference);

    /// <summary>One input the spec supplies and the blueprint answers nothing for, which a dimension of the same name answers.</summary>
    private static InputDeclaration Plain(string name) =>
        Declare.SuppliedBy(InputProvider.Spec, name, """{"type":"string"}""");

    private static JsonObject Values(InputResolution resolution) =>
        JsonNode.Parse(resolution.Json ?? "{}")!.AsObject();

    /// <summary>What one reference resolves to, through a schema of one property reading it.</summary>
    private static JsonNode? Read(string reference, ResolutionContext context) =>
        Values(InputResolver.ResolveDeclared(Schema(Ref("v", reference)), context))["v"];

    // Why: every closed name has to come back with something, because a blueprint that names one was allowed
    // to publish on the promise that it would.
    [TestMethod]
    public void EveryClosedNameInTheVocabulary_IsAnswered_WhenTheRunHasTheSubject()
    {
        var context = Context(
            Checkout,
            new ArtifactIdentity("ghcr.io/northwind/checkout", "1.4.2", "sha256:abc"),
            "2.1.0");

        (string Reference, string Expected)[] expected =
        [
            ("component.name", "checkout"),
            ("component.namespace", "northwind"),
            ("component.qualifiedName", "northwind/checkout"),
            ("environment.name", "prod"),
            ("environment.namespace", "northwind"),
            ("environment.qualifiedName", "northwind/prod"),
            ("environment.type", "Production"),
            ("environment.stage", "prod"),
            ("environment.slot.name", "eu-west"),
            ("target.name", "aws/nonproduction"),
            ("target.provider", "aws"),
            ("target.type", "Kubernetes"),
            ("spec.version", "2.1.0"),
            ("artifact.repository", "ghcr.io/northwind/checkout"),
            ("artifact.tag", "1.4.2"),
            ("artifact.digest", "sha256:abc")
        ];

        foreach (var (reference, value) in expected)
            Assert.AreEqual(value, Read(reference, context)?.GetValue<string>(), reference);

        Assert.IsTrue(Read("target.supportsWorkloadIdentity", context)!.GetValue<bool>());
    }

    // Why: azurerm takes no tags for every resource, so its module tags what it makes from this map. Without it, nothing
    // in Azure said which instance made a resource.
    [TestMethod]
    public void TheInstancesMarks_AreAMapOfTags_ByTheNamesAzureTakes()
    {
        var instance = Guid.CreateVersion7();
        var context = Context(Checkout) with { Mark = new InstanceMarkIdentity(instance, "resource") };

        var marks = Read("instance.marks", context)!.AsObject();

        Assert.AreEqual(instance.ToString(), marks["lembos-instance"]!.GetValue<string>());
        Assert.AreEqual("resource", marks["lembos-instance-type"]!.GetValue<string>());
        Assert.AreEqual(2, marks.Count);
    }

    // Why: the two roots a destination defines rather than the platform. Their keys are held to a contract when a
    // blueprint is written; resolving them is by key alone.
    [TestMethod]
    public void TheOpenLeafRoots_ResolveByKey()
    {
        Assert.AreEqual("ie", Read("environment.slot.dimensions.country", Context())!.GetValue<string>());
        Assert.AreEqual("northwind-prod", Read("environment.outputs.clusterName", Context())!.GetValue<string>());
        Assert.AreEqual(3, Read("environment.outputs.nodeCount", Context())!.GetValue<int>());
    }

    // Why: a component blueprint has one subject root and a resource blueprint the other, and an environment's
    // foundation has neither. Writing the wrong one is refused, but a run whose subject is not what the blueprint
    // was written for still resolves it to nothing, and reports it.
    [TestMethod]
    public void ASubjectRootTheRunDoesNotHave_ResolvesToNothing_AndIsReported()
    {
        var component = InputResolver.ResolveDeclared(
            Declare.InputsOf(BlueprintType.Resource, Ref("v", "resource.name")), Context(Checkout));
        var foundation = InputResolver.ResolveDeclared(Schema(Ref("v", "component.name")), Context());

        Assert.IsFalse(Values(component).ContainsKey("v"));
        CollectionAssert.Contains(component.Unresolved.ToList(), "resource.name");
        Assert.IsFalse(Values(foundation).ContainsKey("v"));
    }

    // Why: a build known only by its digest has no tag, and the digest is not one an image takes.
    [TestMethod]
    public void AnUntaggedBuild_AnswersNothingForItsTag()
    {
        var context = Context(Checkout, new ArtifactIdentity("ghcr.io/northwind/checkout", null, "sha256:abc"));

        Assert.IsNull(Read("artifact.tag", context));
        Assert.AreEqual("sha256:abc", Read("artifact.digest", context)!.GetValue<string>());
    }

    // Why: the case that produced `northwind/prod` as a Kubernetes namespace. A slot's namespace is a template
    // over two names, and which value a parameter takes is the schema's decision.
    [TestMethod]
    public void ATemplate_IsRenderedFromItsHoles()
    {
        var values = Values(InputResolver.ResolveDeclared(
            Schema(Declare.Templated("namespace", "{{ environment.name }}-{{ environment.slot.name }}")),
            Context()));

        Assert.AreEqual("prod-eu-west", values["namespace"]!.GetValue<string>());
    }

    // Why: a template with a hole it cannot fill would render a name with a gap in it — `cart..local`. Left out
    // and reported, so the module reports the argument missing and the run says which name was not there.
    [TestMethod]
    public void ATemplateWithAnUnfilledHole_IsLeftOut_AndTheHoleReported()
    {
        var resolution = InputResolver.ResolveDeclared(
            Schema(Declare.Templated("host", "{{ environment.slot.name }}.{{ environment.outputs.baseDomain }}")),
            Context());

        Assert.IsFalse(Values(resolution).ContainsKey("host"));
        CollectionAssert.Contains(resolution.Unresolved.ToList(), "environment.outputs.baseDomain");
    }

    // Why: a secret reaches the module as the pointer it mounts and never as its value — the platform holds no vault
    // client, and a value sent as a variable would land in the tool's own state (ADR014). The path is filled per run,
    // so one answer names each environment's secret.
    [TestMethod]
    public void ASecret_ResolvesToAReference_WithItsPathFilled()
    {
        var values = Values(InputResolver.ResolveDeclared(
            Schema(Declare.Secret("database", "secret/{{ environment.name }}/checkout", "password", "7")), Context()));

        var reference = values["database"]!["secretRef"]!;
        Assert.AreEqual("secret/prod/checkout", reference["vault"]!.GetValue<string>());
        Assert.AreEqual("password", reference["key"]!.GetValue<string>());
        Assert.AreEqual("7", reference["version"]!.GetValue<string>());
    }

    // Why: without a version the workload reads what is current, so a rotation needs no release — and a version that
    // was never written must not be sent as an empty one, which a mount would read as a version that does not exist.
    [TestMethod]
    public void ASecretWithNoVersion_SendsNone()
    {
        var values = Values(InputResolver.ResolveDeclared(Schema(Declare.Secret("database", "secret/checkout", "password")), Context()));

        Assert.IsFalse(values["database"]!["secretRef"]!.AsObject().ContainsKey("version"));
    }

    // Why: a path with a hole the run cannot fill would name a secret that does not exist; left out, the module says
    // what it is missing, as it does for a template.
    [TestMethod]
    public void ASecretWhosePathCannotBeFilled_IsLeftOut()
    {
        var resolution = InputResolver.ResolveDeclared(
            Schema(Declare.Secret("database", "secret/{{ environment.outputs.vaultMount }}/checkout", "password")), Context());

        Assert.IsFalse(Values(resolution).ContainsKey("database"));
        CollectionAssert.Contains(resolution.Unresolved.ToList(), "environment.outputs.vaultMount");
    }

    // Why: a module refuses an argument it does not declare, so an unresolved parameter has to be absent from the
    // document rather than present and empty.
    [TestMethod]
    public void AnUnresolvedParameter_IsAbsentFromTheValues()
    {
        var values = Values(InputResolver.ResolveDeclared(
            Schema(Ref("cluster", "environment.outputs.clusterName"), Ref("missing", "environment.outputs.nope")),
            Context()));

        Assert.IsTrue(values.ContainsKey("cluster"));
        Assert.IsFalse(values.ContainsKey("missing"), "An unresolved parameter was sent anyway.");
    }

    // Why: `region` is the case that matters — a module takes it by its own name, and the dimension answers it.
    [TestMethod]
    public void ADimensionNamedByAParameter_IsPassed_AndOneNobodyNamedIsNot()
    {
        var values = Values(InputResolver.ResolveDeclared(Schema(Plain("region")), Context()));

        Assert.AreEqual("eu-west-1", values["region"]!.GetValue<string>());
        Assert.IsFalse(values.ContainsKey("country"), "A dimension no parameter declares was sent.");
    }

    // Why: an environment's foundation is built once for every slot (ADR005). A dimension answering its `region` by
    // name built the one landing zone in whichever slot's region the run happened to start from.
    [TestMethod]
    public void AtAnEnvironmentsFoundation_NoDimensionAnswersAnInput()
    {
        var values = Values(InputResolver.ResolveDeclared(Schema(Plain("region")), Context().ForFoundation()));

        Assert.IsFalse(values.ContainsKey("region"));
    }

    // Why: Terraform refuses an argument a module has no variable for, so a blueprint declaring no inputs is sent only
    // what was supplied — nothing guessed for it.
    [TestMethod]
    public void ABlueprintDeclaringNothing_IsSentOnlyWhatWasSupplied()
    {
        Assert.IsEmpty(Values(InputResolver.ResolveDeclared([], Context())));
        Assert.AreEqual(3, Values(InputResolver.ResolveDeclared([], Context(), """{"replicas":3}"""))["replicas"]!.GetValue<int>());
    }

    /// <summary>The web-service chart's own shape: who this is, and which image, each answered member by member.</summary>
    private static IReadOnlyCollection<InputDefinition> MemberWiseSchema => Schema(
        Declare.Members("lembos", provider: null,
            ("component", "component.qualifiedName"),
            ("environment", "environment.name"),
            ("slot", "environment.slot.name"),
            ("specVersion", "spec.version")),
        Declare.Members("image", provider: null,
            ("repository", "artifact.repository"),
            ("digest", "artifact.digest")),
        Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}"""));

    // Why: a member-wise answer read as "declares nothing" rendered the chart with its empty defaults and
    // an ingress host of cart-service..local.
    [TestMethod]
    public void AMemberWiseDeclaration_IsAnsweredMemberByMember()
    {
        var context = Context(
            new SubjectIdentity("cart-service", "checkout", "checkout/cart-service", IsResource: false),
            new ArtifactIdentity("ghcr.io/northwind/web", "sha-1", "sha256:abc"),
            "1.0.2");

        var values = Values(InputResolver.ResolveDeclared(MemberWiseSchema, context));

        Assert.AreEqual("checkout/cart-service", values["lembos"]!["component"]!.GetValue<string>());
        Assert.AreEqual("prod", values["lembos"]!["environment"]!.GetValue<string>());
        Assert.AreEqual("eu-west", values["lembos"]!["slot"]!.GetValue<string>());
        Assert.AreEqual("1.0.2", values["lembos"]!["specVersion"]!.GetValue<string>());
        Assert.AreEqual("sha256:abc", values["image"]!["digest"]!.GetValue<string>());
    }

    // Why: what the spec supplies — replicas, ports — has to reach the module, with the placement's values as the
    // base and the platform's answer standing where both name a member.
    [TestMethod]
    public void ThePlacementsValues_AreTheBase_AndThePlatformsWinWhereBothSpeak()
    {
        var context = Context(
            new SubjectIdentity("cart-service", "checkout", "checkout/cart-service", IsResource: false),
            new ArtifactIdentity("ghcr.io/northwind/web", "sha-1", "sha256:abc"));

        var values = Values(InputResolver.ResolveDeclared(
            MemberWiseSchema, context,
            specValuesJson: """{"replicas":2,"image":{"pullPolicy":"Always","digest":"sha256:stale"}}"""));

        Assert.AreEqual(2, values["replicas"]!.GetValue<int>());
        Assert.AreEqual("Always", values["image"]!["pullPolicy"]!.GetValue<string>());
        Assert.AreEqual("sha256:abc", values["image"]!["digest"]!.GetValue<string>());
    }

    // Why: an input with a provider and an answer is a default that side may move (ADR014). Laying the blueprint's
    // answer over what was supplied made every such default immovable at run time, whatever the form had offered.
    [TestMethod]
    public void ADefaultOpenToASide_IsMovedByWhatThatSideSupplied_MemberByMember()
    {
        // Given
        var inputs = Schema(
            new InputDeclaration("size",
                Bindings: [InputBinding.Literal(string.Empty, "\"small\"").WithProvider(InputProvider.Spec)]),
            new InputDeclaration("ingress",
                Bindings:
                [
                    InputBinding.Literal("enabled", "false").WithProvider(InputProvider.Spec),
                    InputBinding.FromTemplate("host", "{{ environment.slot.name }}.example.com").WithProvider(InputProvider.Spec)
                ]));

        // When
        var values = Values(InputResolver.ResolveDeclared(
            inputs, Context(), specValuesJson: """{"size":"large","ingress":{"enabled":true}}"""));

        // Then
        Assert.AreEqual("large", values["size"]!.GetValue<string>());
        Assert.IsTrue(values["ingress"]!["enabled"]!.GetValue<bool>());
        Assert.AreEqual("eu-west.example.com", values["ingress"]!["host"]!.GetValue<string>());
    }
}
