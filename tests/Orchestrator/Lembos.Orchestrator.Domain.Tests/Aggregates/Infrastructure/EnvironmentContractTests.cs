using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// What a blueprint may read as <c>environment.outputs.*</c> and <c>environment.slot.dimensions.*</c>: what the
/// environment blueprints it runs on promise — their outputs, those each environment declares, the fallbacks that
/// keep a renamed one resolving, and the dimensions they require of every slot (ADR014).
/// </summary>
[TestClass]
public class EnvironmentContractTests
{
    private static BlueprintArtifactSource GitSource() =>
        new GitSource("https://github.com/acme/blueprints", "main", "modules/zone");

    private static EnvironmentBlueprint CreateZone(
        string name,
        BlueprintToolType tool = BlueprintToolType.Terraform) =>
        new(QualifiedName.In("platform", name), tool, Guid.CreateVersion7(), null, null);

    private static ComponentBlueprint CreateComponent(string name) =>
        new(QualifiedName.In("platform", name), BlueprintToolType.Helm, Guid.CreateVersion7(), null, null);

    private static BlueprintVersion EmptyDraft(Blueprint blueprint, string tag = "1.0.0") =>
        blueprint.DraftNewVersion(tag, copyFrom: null, description: null, createdByUserId: null);

    private static EnvironmentBlueprintVersion Zone(string name, params OutputDeclaration[] outputs) =>
        CreateZone(name).PublishNewVersion("1.0.0", GitSource(), null, null, outputs, null, null, null);

    private static OutputDeclaration Output(string name, string? type = null) =>
        new(name, type);

    // ── Declared outputs ──

    // Why: a declared output is a promise each environment version keeps, and nothing keeps one for a component.
    [TestMethod]
    public void ADeclaredOutput_IsAnEnvironmentBlueprintsOnly()
    {
        // Given
        var component = CreateComponent("web");
        var draft = EmptyDraft(component);

        // When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => component.AddDraftOutput(
            draft.Id, null, new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false)), null));

        // Then
        Assert.Contains("'platform/web' is a Component blueprint, which no environment version answers for", refusal.Message);
    }

    // Why: Terraform publishes its own outputs and Helm maps every one, and a declared output is neither — so the
    // tool rule must leave it out, or no Helm or Terraform landing zone could declare one.
    [TestMethod]
    public void ADeclaredOutput_FitsEitherTool()
    {
        // Given
        var declared = new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false));

        // When
        var terraform = Zone("terraform-zone", declared);
        var helm = CreateZone("helm-zone", BlueprintToolType.Helm)
            .PublishNewVersion("1.0.0", GitSource(), null, null, [declared], null, null, null);

        // Then
        Assert.IsInstanceOfType<DeclaredOutput>(terraform.OutputsAt(EnvironmentLevel.Foundation).Single().Source);
        Assert.IsInstanceOfType<DeclaredOutput>(helm.OutputsAt(EnvironmentLevel.Foundation).Single().Source);
    }

    // ── The vocabulary, enforced ──

    // Why: the grammar accepted these, and each resolves to nothing wherever the blueprint that wrote it is built.
    [TestMethod]
    public void AReadTheBlueprintsVocabularyDoesNotOffer_IsRefusedWhenWritten()
    {
        // Given
        var component = CreateComponent("web");
        var zone = CreateZone("zone");
        var database = new ResourceBlueprint(
            QualifiedName.In("platform", "db"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => component.AddDraftInput(
            EmptyDraft(component).Id, null, Declare.Reads("name", "resource.name"), null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => zone.AddDraftInput(
            EmptyDraft(zone).Id, EnvironmentLevel.Foundation, Declare.Reads("tier", "environment.outputs.tier"), null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            database.AddDraftInput(Guid.Empty, null, Declare.Derived("labels", "config"), null));
    }

    // ── Runs on ──

    // Why: an environment blueprint is what others are designed against; naming one under another is a loop. Loaded
    // by id to name what it runs on, one is refused saying what it is.
    [TestMethod]
    public void AnEnvironmentBlueprint_RunsOnNothing()
    {
        Blueprint zone = CreateZone("zone");

        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => WorkloadBlueprint.Of(zone));

        Assert.Contains("'platform/zone' is an environment blueprint", refusal.Message);
        Assert.Contains("runs on nothing itself", refusal.Message);
    }

    // Why: the set is content — two versions running on different landing zones are different versions — and a
    // version drafted from another starts where it left off.
    [TestMethod]
    public void TheEnvironmentsAVersionRunsOn_AreContent_AndCarriedForward()
    {
        // Given
        var component = CreateComponent("web");
        var draft = (WorkloadBlueprintVersion)EmptyDraft(component);
        var before = draft.ContentHash;
        var zoneId = Guid.CreateVersion7();

        // When
        component.SetDraftRunsOn(draft.Id, [zoneId, zoneId], null);
        var next = (WorkloadBlueprintVersion)component.DraftNewVersion("2.0.0", draft, null, null);

        // Then
        Assert.AreNotEqual(before, draft.ContentHash);
        Assert.AreSequenceEqual([zoneId], draft.RunsOn);
        Assert.AreSequenceEqual([zoneId], next.RunsOn);
    }

    // ── The contract ──

    // Why: a name only one landing zone publishes resolves in some environments and not others.
    [TestMethod]
    public void TheContract_IsWhatEveryLandingZonePublishes()
    {
        // Given
        var eks = Zone("eks", Output("cluster_name"), Output("ingress_domain"));
        var aks = Zone("aks", Output("cluster_name"), Output("resource_group"));

        // When
        var contract = EnvironmentContract.Of([("platform/eks", eks), ("platform/aks", aks)]);

        // Then
        Assert.AreSequenceEqual(["cluster_name"], contract.Outputs.Select(output => output.Name).ToList());
    }

    // Why: a version written against a fallback would be written against a name already on its way out.
    [TestMethod]
    public void AFallback_IsNotPartOfTheContract()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null, outputs: [Output("ingress_class")]);
        zone.SetDraftOutputFallback(draft.Id, "ingressClassName", "outputs.ingress_class", null);

        // When
        var contract = EnvironmentContract.Of([("platform/zone", draft)]);

        // Then
        Assert.IsTrue(contract.Publishes("ingress_class"));
        Assert.IsFalse(contract.Publishes("ingressClassName"));
    }

    // Why: the failure the contract exists to move earlier — a misspelt name found by whoever deploys next.
    [TestMethod]
    public void AReadOutsideTheContract_IsNamed()
    {
        // Given
        var contract = EnvironmentContract.Of([("platform/zone", Zone("zone", Output("ingress_domain")))]);
        var inputs = Declare.Inputs(Declare.Reads("domain", "environment.outputs.ingres_domain"));

        // When
        var problems = contract.Problems(inputs.Single());

        // Then
        Assert.HasCount(1, problems);
        Assert.Contains("environment.outputs.ingres_domain", problems[0]);
        Assert.Contains("ingress_domain", problems[0]);
    }

    // Why: a whole value read into an input of another type is a plan that fails, whatever the name.
    [TestMethod]
    public void AReadOfTheWrongType_IsNamed_AndATemplatesHoleIsNot()
    {
        // Given
        var contract = EnvironmentContract.Of([("platform/zone", Zone("zone", Output("zones", """{"type":"array"}""")))]);
        var read = Declare.Inputs(new InputDeclaration(
            "zone", """{"type":"string"}""",
            Bindings: [InputBinding.Read(string.Empty, "environment.outputs.zones")]));
        var templated = Declare.Inputs(new InputDeclaration(
            "zone", """{"type":"string"}""",
            Bindings: [InputBinding.FromTemplate(string.Empty, "{{ environment.outputs.zones }}")]));

        // When / Then
        Assert.HasCount(1, contract.Problems(read.Single()));
        Assert.IsEmpty(contract.Problems(templated.Single()));
    }

    // Why: a landing zone still being written publishes nothing yet, and saying so beats listing no names.
    [TestMethod]
    public void ALandingZoneWithNoRunnableVersion_IsSaidToPublishNothing()
    {
        var contract = EnvironmentContract.Of([("platform/zone", null)]);
        var inputs = Declare.Inputs(Declare.Reads("tier", "environment.outputs.tier"));

        Assert.Contains("'platform/zone' has no runnable version", contract.Problems(inputs.Single()).Single());
    }

    // ── Output fallbacks ──

    // Why: a name has one source. A fallback beside an output of the same name, or reading one the level does
    // not publish, answers nothing anyone could tell was being read.
    [TestMethod]
    public void AFallback_NeverShadowsAName_AndReadsOnlyWhatTheLevelPublishes()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null, outputs: [Output("ingress_class")]);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            zone.SetDraftOutputFallback(draft.Id, "ingress_class", "\"alb\"", null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            zone.SetDraftOutputFallback(draft.Id, "ingressClassName", "outputs.nope", null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            zone.SetDraftOutputFallback(draft.Id, "ingressClassName", "alb", null));
    }

    // Why: what runs on an environment reads both levels' outputs as one set; a fallback checked against one level
    // was accepted beside the other level's output of the same name — never read — and refused reading an output
    // only the slot level publishes, which resolution would have answered.
    [TestMethod]
    public void AFallback_SeesBothLevelsAsOneSetOfNames()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = zone.DraftNewVersion(
            "1.0.0", GitSource(), null, null, null,
            composition: new BlueprintComposition(new TerraformTool(GitSource()), []),
            outputs: [Output("cluster_name")], slotOutputs: [new OutputDeclaration("namespace")]);

        // When
        zone.SetDraftOutputFallback(draft.Id, "k8sNamespace", "outputs.namespace", null);

        // Then
        Assert.AreEqual("outputs.namespace", draft.FallbackFor("k8sNamespace")!.Written);
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            zone.SetDraftOutputFallback(draft.Id, "namespace", "\"default\"", null));
    }

    // Why: retiring a fallback is a decision the impact analysis informs, not a side effect of drafting the next
    // version — and an output added under the fallback's name would make two sources of one name.
    [TestMethod]
    public void AFallback_IsCarriedForward_AndHoldsItsNameAgainstANewOutput()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null, outputs: [Output("ingress_class")]);
        zone.SetDraftOutputFallback(draft.Id, "ingressClassName", "outputs.ingress_class", null);

        // When
        var next = (EnvironmentBlueprintVersion)zone.DraftNewVersion("2.0.0", draft, null, null);

        // Then
        Assert.AreEqual("outputs.ingress_class", next.FallbackFor("ingressClassName")!.Written);
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            zone.AddDraftOutput(next.Id, EnvironmentLevel.Foundation, Output("ingressClassName"), null));
    }

    // Why: a fallback reading an output removed after it was written would answer nothing in every environment.
    [TestMethod]
    public void AFallbackReadingAnOutputSinceRemoved_IsRefusedAtPublish()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = zone.DraftNewVersion("1.0.0", GitSource(), null, null, null, outputs: [Output("ingress_class")]);
        zone.SetDraftOutputFallback(draft.Id, "ingressClassName", "outputs.ingress_class", null);
        zone.RemoveDraftOutput(draft.Id, EnvironmentLevel.Foundation, "ingress_class", null);
        zone.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.Available, null, "sha256:found", DateTimeOffset.UtcNow);

        // When
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => zone.PublishVersion(draft.Id, null));

        // Then
        Assert.Contains("outputs.ingress_class", error.Message);
    }

    // Why: a literal and a read are answered differently, and a read of an output nothing produced answers nothing.
    [TestMethod]
    public void AFallback_AnswersALiteral_OrWhatItsOutputWasPublishedAs()
    {
        var literal = OutputFallback.Parse("class", "\"alb\"");
        var read = OutputFallback.Parse("class", "outputs.ingress_class");
        var published = new Dictionary<string, string> { ["ingress_class"] = "\"nginx\"" };

        Assert.AreEqual("\"alb\"", literal.Answer(published));
        Assert.AreEqual("\"nginx\"", read.Answer(published));
        Assert.IsNull(read.Answer(new Dictionary<string, string>()));
    }

    // ── Nothing named, nothing read ──

    // Why: an output and a dimension are names each destination defines. With no landing zone named, a blueprint
    // written once for all of them could only read them as gaps the module's default fills, silently.
    [TestMethod]
    public void AVersionNamingNoLandingZone_ReadsNoOutputAndNoDimension()
    {
        // Given
        var inputs = Declare.Inputs(
            Declare.Reads("tier", "environment.outputs.tier"),
            Declare.Reads("region", "environment.slot.dimensions.region"));

        // When
        var problems = inputs.SelectMany(EnvironmentContract.None.Problems).ToList();
        var offered = ValueVocabulary.For(BlueprintType.Component, level: null, EnvironmentContract.None);

        // Then
        Assert.HasCount(2, problems);
        Assert.IsTrue(problems.All(problem => problem.Contains("names no environment blueprint it runs on", StringComparison.Ordinal)));
        Assert.DoesNotContain(name => name.Name.StartsWith("environment.outputs.", StringComparison.Ordinal)
                                           || name.Name.StartsWith("environment.slot.dimensions.", StringComparison.Ordinal), offered);
    }

    // ── Required dimensions ──

    // Why: a dimension is required of every slot of an environment, so requiring one is a different version — and
    // dropped by drafting the next version, it would leave every slot free to lack it.
    [TestMethod]
    public void ADimension_IsContent_AndCarriedForward()
    {
        // Given
        var zone = CreateZone("zone");
        var draft = EmptyDraft(zone);
        var before = draft.ContentHash;

        // When
        zone.SetDraftDimension(draft.Id, "region", "Where the slot is built.", null);
        var next = (EnvironmentBlueprintVersion)zone.DraftNewVersion("2.0.0", draft, null, null);

        // Then
        Assert.AreNotEqual(before, draft.ContentHash);
        Assert.AreSequenceEqual(["region"], next.Dimensions.Select(dimension => dimension.Name).ToList());
    }

    // Why: a dimension only one landing zone requires is missing from the slots of the others.
    [TestMethod]
    public void TheContract_HoldsTheDimensionsEveryLandingZoneRequires_AndOffersThem()
    {
        // Given
        var eks = CreateZone("eks")
            .PublishNewVersion("1.0.0", GitSource(), null, null, null, null, null, null,
                dimensions: [new DimensionDefinition("region"), new DimensionDefinition("country")]);
        var aks = CreateZone("aks")
            .PublishNewVersion("1.0.0", GitSource(), null, null, null, null, null, null,
                dimensions: [new DimensionDefinition("region")]);

        // When
        var contract = EnvironmentContract.Of([("platform/eks", eks), ("platform/aks", aks)]);
        var problems = Declare.Inputs(Declare.Reads("country", "environment.slot.dimensions.country"))
            .SelectMany(contract.Problems)
            .ToList();

        // Then
        Assert.AreSequenceEqual(["region"], contract.Dimensions.Select(dimension => dimension.Name).ToList());
        Assert.Contains(name => name is { Name: "environment.slot.dimensions.region", AlwaysResolvable: true }, ValueVocabulary.For(BlueprintType.Resource, level: null, contract));
        Assert.Contains("They have in common: region", problems.Single());
    }

    // Why: an environment's foundation is shared by the slots it serves, so it has no one slot to read a dimension
    // of; the environment answers it instead.
    [TestMethod]
    public void AnEnvironmentsFoundation_ReadsNoDimension()
    {
        var zone = CreateZone("zone");

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => zone.AddDraftInput(
            EmptyDraft(zone).Id,
            EnvironmentLevel.Foundation,
            Declare.Reads("region", "environment.slot.dimensions.region"),
            null));

        Assert.Contains("leave 'region' to the environment", error.Message);
    }

    // Why: the foundation is built once and shared by every slot (ADR005); reading a slot's name or its
    // dimensions there named the one landing zone after whichever slot its run happened to start from.
    [TestMethod]
    public void AnEnvironmentsFoundation_IsOfferedNothingAboutASlot()
    {
        var foundation = ValueVocabulary.For(BlueprintType.Environment, EnvironmentLevel.Foundation).Select(name => name.Name).ToList();
        var slot = ValueVocabulary.For(BlueprintType.Environment, EnvironmentLevel.Slot).Select(name => name.Name).ToList();
        var zone = CreateZone("zone");

        Assert.DoesNotContain("environment.slot.name", foundation);
        Assert.DoesNotContain(name => name.StartsWith("derived:", StringComparison.Ordinal), foundation);
        Assert.Contains("environment.slot.name", slot);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => zone.AddDraftInput(
            EmptyDraft(zone).Id, EnvironmentLevel.Foundation, Declare.Reads("stamp", "environment.slot.name"), null));
    }
}
