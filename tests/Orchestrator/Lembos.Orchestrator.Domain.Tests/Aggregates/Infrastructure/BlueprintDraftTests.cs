using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A version is a draft from its author's first act, edited section by section, with its source saved only once
/// a check has found it — and its inputs and outputs are rows, each refused when it is written wrong.
/// </summary>
[TestClass]
public class BlueprintDraftTests
{
    private static BlueprintArtifactSource GitSource(string reference = "main") =>
        new GitSource("https://github.com/acme/blueprints", reference, "charts/web");

    private static ComponentBlueprint CreateBlueprint(BlueprintToolType tool = BlueprintToolType.Helm) =>
        new(QualifiedName.In("platform", "web"), tool, Guid.CreateVersion7(), null, null);

    private static EnvironmentBlueprint CreateEnvironmentBlueprint() =>
        new(QualifiedName.In("platform", "zone"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

    private static BlueprintVersion EmptyDraft(Blueprint blueprint, string tag = "1.0.0") =>
        blueprint.DraftNewVersion(tag, copyFrom: null, description: null, createdByUserId: null);

    private static EnvironmentBlueprintVersion EmptyDraft(EnvironmentBlueprint blueprint) =>
        (EnvironmentBlueprintVersion)blueprint.DraftNewVersion("1.0.0", copyFrom: null, description: null, createdByUserId: null);

    private static void Found(Blueprint blueprint, BlueprintVersion version, BlueprintArtifactSource source) =>
        blueprint.RecordDraftSourceCheck(
            version.Id, source, BlueprintVersionAvailability.Available, null, "sha256:found", DateTimeOffset.UtcNow);

    // ── Who may supply an input ──

    // Why: an environment version answers its own blueprint's inputs and nothing answers a component's on an
    // environment's behalf, so one left to the environment would publish an obligation no editor can meet.
    [TestMethod]
    public void AComponentsInput_CannotBeLeftToTheEnvironment_HoweverItIsWritten()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        var replicas = blueprint.AddDraftInput(
            draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}"""), null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.AddDraftInput(
            draft.Id, null, Declare.SuppliedBy(InputProvider.Environment, "instanceClass"), null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.UpdateDraftInput(
            draft.Id, null, replicas.Name, Declare.SuppliedBy(InputProvider.Environment, "replicas"), null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.DraftNewVersion(
            "2.0.0", GitSource(), null, null, null,
            inputs: [Declare.SuppliedBy(InputProvider.Environment, "instanceClass")]));
    }

    // Why: the environment version is exactly where an environment blueprint's own inputs are answered.
    [TestMethod]
    public void AnEnvironmentBlueprintsInput_MayBeLeftToTheEnvironment()
    {
        var blueprint = CreateEnvironmentBlueprint();
        var draft = EmptyDraft(blueprint);

        var input = blueprint.AddDraftInput(
            draft.Id,
            EnvironmentLevel.Foundation,
            Declare.SuppliedBy(InputProvider.Environment, "nodeCount", """{"type":"integer"}"""),
            null);

        Assert.AreSequenceEqual([InputProvider.Environment], input.Providers);
    }

    // ── Starting one ──

    // Why: reshaping the content is what authoring a version usually is, and the tag is the one thing that must not
    // be copied — a duplicate would be refused for a reason that has nothing to do with what changed.
    [TestMethod]
    public void StartingFromAVersion_CopiesItsContent_AndAsksForItsSourceToBeCheckedAgain()
    {
        // Given
        var blueprint = CreateBlueprint();
        var seed = blueprint.DraftNewVersion(
            "1.0.0", GitSource(), new HelmTool(version: "3.15.0"), null, null,
            inputs: [Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}""")]);

        // When
        var draft = blueprint.DraftNewVersion("1.1.0", seed, "next", null);

        // Then
        Assert.AreEqual("1.1.0", draft.VersionTag);
        Assert.AreEqual(seed.Tool.Source, draft.Tool.Source);
        Assert.AreEqual("replicas", draft.InputsAt(null).Single().Name);
        Assert.IsTrue(draft.IsCheckPending);
    }

    // Why: a draft exists before it has a source, and there is nothing to check until one is proposed.
    [TestMethod]
    public void StartingEmpty_HasNoSource_AndAsksForNoCheck()
    {
        var draft = EmptyDraft(CreateBlueprint());

        Assert.IsNull(draft.Tool.Source);
        Assert.IsFalse(draft.IsCheckPending);
    }

    // ── The source, checked before it is saved ──

    // Why: a draft must never name an artifact nobody has found — the confusion the builder's red Source step was.
    [TestMethod]
    public void AProposedSource_IsNotTheSource_UntilACheckFindsIt()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);

        // When
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);

        // Then
        Assert.IsNull(draft.Tool.Source);
        Assert.IsTrue(draft.IsCandidateCheckPending);

        // When
        Found(blueprint, draft, GitSource());

        // Then
        Assert.AreEqual(GitSource(), draft.Tool.Source);
        Assert.IsNull(draft.CandidateSource);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.AvailabilityStatus);
    }

    // Why: refused, the author is still looking at the coordinate they wrote, and the answer has to stay with it.
    [TestMethod]
    public void ARefusedCandidate_LeavesTheSource_AndKeepsWhatTheCheckFound()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);

        // When
        blueprint.RecordDraftSourceCheck(
            draft.Id, GitSource(), BlueprintVersionAvailability.NotFound, "no such path", null, DateTimeOffset.UtcNow);

        // Then
        Assert.IsNull(draft.Tool.Source);
        Assert.AreEqual(BlueprintVersionAvailability.NotFound, draft.CandidateStatus);
        Assert.AreEqual("no such path", draft.CandidateMessage);
        Assert.IsFalse(draft.IsCandidateCheckPending);
    }

    // Why: an answer about a coordinate the author has since replaced would report one coordinate's check
    // against another — the one race a sheet that stays open invites.
    [TestMethod]
    public void AnAnswerAboutAReplacedCandidate_IsDropped()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource("main"), null);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource("v2"), null);

        // When
        Found(blueprint, draft, GitSource("main"));

        // Then
        Assert.IsNull(draft.Tool.Source);
        Assert.AreEqual(GitSource("v2"), draft.CandidateSource);
        Assert.IsTrue(draft.IsCandidateCheckPending);
    }

    // Why: the escape for a source host that is down must not become a way past the publish check.
    [TestMethod]
    public void ASourceSavedUnchecked_IsTheSource_AndStillHasToBeFoundBeforePublishing()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);

        // When
        blueprint.SaveDraftSourceUnchecked(draft.Id, level: null, GitSource(), null);
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.AreEqual(GitSource(), draft.Tool.Source);
        Assert.IsTrue(draft.IsCheckPending);
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // Why: publishing freezes the content, and a candidate still being fetched would be dropped by it unseen.
    [TestMethod]
    public void ADraftWithASourceStillBeingChecked_CannotBePublished()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);
        Found(blueprint, draft, GitSource());
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource("v2"), null);

        // When
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // Why: a slot-level source is how a slot level comes to exist; nothing else may create one without a source.
    [TestMethod]
    public void AFoundSlotLevelSource_GivesAnEnvironmentDraftItsSlotLevel()
    {
        // Given
        var blueprint = CreateEnvironmentBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Slot, GitSource("slot"), null);

        // When
        Found(blueprint, draft, GitSource("slot"));

        // Then
        Assert.IsNotNull(draft.SlotTool);
        Assert.AreEqual(GitSource("slot"), draft.SlotTool.Source);
    }

    // Why: only an environment blueprint builds something at each slot.
    [TestMethod]
    public void ASlotLevelSource_IsRefused_OnAComponentBlueprint()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);

        var propose = () => blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Slot, GitSource(), null);

        Assert.Contains("Only an environment blueprint has a foundation and builds something at each slot",
            Assert.ThrowsExactly<OrchestratorDomainException>(propose).Message);
    }

    // ── How each level is applied ──

    private static ProvidersRead AwsReading(BlueprintArtifactSource source) =>
        new(source.ToString(), "sha256:found", [ProviderRequirement.For("aws", "hashicorp/aws")]);

    // Why: a level carries its own tool from the moment it is made, so a version never changes tool because its
    // blueprint's declaration did — what a run applies is what the version says.
    [TestMethod]
    public void ALevelNobodyPinned_TakesTheBlueprintsTool_AndKeepsIt()
    {
        // Given
        var blueprint = CreateEnvironmentBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Slot, GitSource("slot"), null);
        Found(blueprint, draft, GitSource("slot"));

        // When
        blueprint.ChangeToolType(BlueprintToolType.Helm, null);

        // Then
        Assert.IsInstanceOfType<TerraformTool>(draft.Tool);
        Assert.IsFalse(draft.Tool.IsPinned);
        Assert.IsInstanceOfType<TerraformTool>(draft.SlotTool!);
    }

    // Why: what a module needs did not change because its author pinned another build of Terraform; dropping the
    // reading would leave the level pending until the next check.
    [TestMethod]
    public void PinningAnotherTerraformVersion_KeepsWhatWasReadOffTheModule()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);
        Found(blueprint, draft, GitSource());
        blueprint.RecordDraftProviders(draft.Id, level: null, AwsReading(GitSource()), null);

        // When
        blueprint.UpdateDraftTool(draft.Id, new ToolChoice(BlueprintToolType.Terraform, "1.9.8"), null);

        // Then
        Assert.AreEqual("1.9.8", draft.Tool.Version);
        Assert.AreEqual("aws", Assert.IsInstanceOfType<ProvidersRead>(draft.ProvidersAt(level: null)).Requirements.Single().LocalName);
    }

    // Why: a chart reaches its cluster alone. A reading kept across the switch would show providers nothing configures.
    [TestMethod]
    public void SwitchingALevelToHelm_DropsWhatWasReadOffTheModule()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);
        Found(blueprint, draft, GitSource());
        blueprint.RecordDraftProviders(draft.Id, level: null, AwsReading(GitSource()), null);

        // When
        blueprint.UpdateDraftTool(draft.Id, new ToolChoice(BlueprintToolType.Helm, "3.16.2"), null);

        // Then
        Assert.IsInstanceOfType<HelmTool>(draft.Tool);
        Assert.IsNull(draft.ProvidersAt(level: null));
    }

    // Why: a drift check reads its list from the version, so a draft holds it like the rest of its content and a
    // published version keeps it. Each tool's rules are in its own words: a chart's would name objects a module never
    // makes, and a module's resources a chart never installs, so either list on the other tool would match nothing.
    [TestMethod]
    public void WhatADriftCheckLeavesOut_IsSetOnItsDraft_InItsToolsWords()
    {
        // Given
        var chart = CreateBlueprint();
        var chartDraft = EmptyDraft(chart);
        var chartHash = chartDraft.ContentHash;
        var module = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var moduleDraft = EmptyDraft(module);
        var moduleHash = moduleDraft.ContentHash;

        // When
        chart.SetDraftDriftIgnores(chartDraft.Id, [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])], null);
        module.SetDraftDriftIgnores(
            moduleDraft.Id, [new ResourceDriftIgnore("aws_autoscaling_group", null, ["desired_capacity"])], null);

        // Then
        Assert.AreEqual("Deployment", ((HelmTool)chartDraft.Tool).DriftIgnores.Single().Kind);
        Assert.AreEqual("aws_autoscaling_group", ((TerraformTool)moduleDraft.Tool).DriftIgnores.Single().Type);
        Assert.AreNotEqual(chartHash, chartDraft.ContentHash);
        Assert.AreNotEqual(moduleHash, moduleDraft.ContentHash);

        var objects = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            module.SetDraftDriftIgnores(moduleDraft.Id, [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])], null));
        Assert.Contains("name resources and their attributes", objects.Message);
        var resources = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            chart.SetDraftDriftIgnores(chartDraft.Id, [new ResourceDriftIgnore("aws_s3_bucket", null, ["tags_all"])], null));
        Assert.Contains("name Kubernetes objects and their fields", resources.Message);
    }

    [TestMethod]
    public void AReadingOfAChartLevel_RecordsNothing()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, level: null, GitSource(), null);
        Found(blueprint, draft, GitSource());

        // When
        var recorded = blueprint.RecordDraftProviders(draft.Id, level: null, AwsReading(GitSource()), null);

        // Then
        Assert.IsFalse(recorded);
        Assert.IsNull(draft.ProvidersAt(level: null));
    }

    // Why: each level is its own module. The slot level's reading is its own, and an edit of the slot level's tool
    // keeps it as the foundation's pin does.
    [TestMethod]
    public void TheSlotLevelsReading_IsItsOwn_AndOutlivesAnEditOfItsTool()
    {
        // Given
        var blueprint = CreateEnvironmentBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Slot, GitSource("slot"), null);
        Found(blueprint, draft, GitSource("slot"));

        // When
        blueprint.RecordDraftProviders(draft.Id, EnvironmentLevel.Slot, AwsReading(GitSource("slot")), null);
        blueprint.UpdateDraftComposition(draft.Id, keepSlotLevel: true, new ToolChoice(BlueprintToolType.Terraform, "1.9.8"), [], null);

        // Then
        Assert.IsNull(draft.ProvidersAt(EnvironmentLevel.Foundation));
        Assert.AreEqual("1.9.8", draft.SlotTool!.Version);
        Assert.AreEqual("aws", Assert.IsInstanceOfType<ProvidersRead>(draft.ProvidersAt(EnvironmentLevel.Slot)).Requirements.Single().LocalName);
    }

    // ── Sections and standing ──

    // Why: a workload instance pinned to a published version must resolve to the same bytes every time.
    [TestMethod]
    public void APublishedVersion_CannotBeChanged()
    {
        // Given
        var blueprint = CreateBlueprint();
        var published = blueprint.PublishNewVersion(
            "1.0.0", GitSource(), new HelmTool(version: "3.15.0"), null, null, null, null, null);

        // When
        var change = () => blueprint.UpdateDraftTool(published.Id, new ToolChoice(BlueprintToolType.Helm, "3.16.0"), null);
        var add = () => blueprint.AddDraftInput(
            published.Id, null, Declare.SuppliedBy(InputProvider.Spec, "replicas"), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
        Assert.ThrowsExactly<OrchestratorDomainException>(add);
    }

    // Why: an archived blueprint is not on offer, so revising a version of it is work nobody intends to use.
    [TestMethod]
    public void ADraftOnAnArchivedBlueprint_CannotBeChanged()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.Archive("replaced", null);

        var change = () => blueprint.UpdateDraftNotes(draft.Id, "late", null);

        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // Why: the draft exists from the first sheet, so a mistyped tag must not mean discarding it — and a tag
    // another version holds would make a pin ambiguous.
    [TestMethod]
    public void RenamingADraft_ChangesItsTag_AndRefusesOneAnotherVersionHolds()
    {
        // Given
        var blueprint = CreateBlueprint();
        EmptyDraft(blueprint, "1.0.0");
        var draft = EmptyDraft(blueprint, "1.0.1");

        // When
        blueprint.RenameDraftVersion(draft.Id, "1.1.0", null);
        var taken = () => blueprint.RenameDraftVersion(draft.Id, "1.0.0", null);

        // Then
        Assert.AreEqual("1.1.0", draft.VersionTag);
        Assert.ThrowsExactly<OrchestratorDomainException>(taken);
    }

    // Why: removal rather than withdrawal, so an abandoned draft does not reserve its tag forever.
    [TestMethod]
    public void DiscardingADraft_RemovesItAndFreesTheTag()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint, "1.4.0");

        blueprint.DiscardDraftVersion(draft.Id, null);
        var reused = EmptyDraft(blueprint, "1.4.0");

        Assert.HasCount(1, blueprint.Versions);
        Assert.AreNotEqual(draft.Id, reused.Id);
    }

    // ── Inputs ──

    // Why: the rule ADR014 exists to enforce. An input nobody supplies and the blueprint does not answer could be
    // placed by no editor, and the first anyone would hear of it is the module running without it.
    [TestMethod]
    public void AnInputWithNoProviderAndNoAnswer_IsRefused()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);

        var add = () => blueprint.AddDraftInput(draft.Id, null, new InputDeclaration("replicas"), null);

        Assert.ThrowsExactly<OrchestratorDomainException>(add);
    }

    // Why: a whole value beside a member of it would leave the resolver to guess which one wins.
    [TestMethod]
    public void AnInputAnsweredWholeAndByMember_IsRefused()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);

        var add = () => blueprint.AddDraftInput(draft.Id, null, new InputDeclaration(
            "image",
            Bindings: [InputBinding.Read("", "artifact.repository"), InputBinding.Read("tag", "artifact.tag")]), null);

        Assert.ThrowsExactly<OrchestratorDomainException>(add);
    }

    // Why: a reference that is wrong is refused when it is written, in front of the person who wrote it.
    [TestMethod]
    public void AReferenceOutsideTheVocabulary_IsRefusedWhenWritten()
    {
        var read = () => InputBinding.Read("", "artifact.nonsense");

        Assert.ThrowsExactly<OrchestratorDomainException>(read);
    }

    // Why: two inputs of one name would make "which one did the spec answer" unanswerable.
    [TestMethod]
    public void TwoInputsOfOneName_AreRefused()
    {
        var blueprint = CreateBlueprint();
        var draft = EmptyDraft(blueprint);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "replicas"), null);

        var again = () => blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Environment, "replicas"), null);

        Assert.ThrowsExactly<OrchestratorDomainException>(again);
    }

    // Why: an input is often partly the platform's and partly the developer's — the image it runs and how it is
    // pulled. A provider per member is what says so; one for the whole input forced it all one way or the other.
    [TestMethod]
    public void AMembersProvider_IsItsOwn_AndAnObjectWrittenWholeIsJudgedByItsMembers()
    {
        // Given
        var image = Declare.Inputs(new InputDeclaration("image",
            """{"type":"object","properties":{"tag":{"type":"string"},"pullPolicy":{"type":"string"}}}""",
            Bindings:
            [
                InputBinding.Read("tag", "artifact.tag"),
                InputBinding.Supplied("pullPolicy", InputProvider.Spec)
            ])).Single();

        // When / Then
        Assert.AreSequenceEqual([InputProvider.Spec], image.Providers);
        Assert.IsTrue(image.SupplyAt(InputProvider.Spec, "pullPolicy").IsOpen);
        Assert.IsTrue(image.SupplyAt(InputProvider.Spec, string.Empty, """{"pullPolicy":"Always"}""").IsOpen);
        Assert.AreEqual(SupplyRefusal.Closed, image.SupplyAt(InputProvider.Spec, "tag").Refusal);
        Assert.AreEqual(SupplyRefusal.Closed, image.SupplyAt(InputProvider.Spec, string.Empty, """{"tag":"v2"}""").Refusal);
        Assert.AreEqual(SupplyRefusal.OtherSide, image.SupplyAt(InputProvider.Environment, "pullPolicy").Refusal);
        Assert.AreEqual(SupplyRefusal.Nobody, image.SupplyAt(InputProvider.Spec, "digest").Refusal);
    }

    // Why: a secret resolves to a reference the module mounts — an object — so answering a place that takes a string
    // would hand the module a value its own type refuses, discovered only when it plans.
    [TestMethod]
    public void ASecret_AnswersOnlyAPlaceThatTakesAnObject()
    {
        // Given
        var blueprint = CreateBlueprint();
        var secret = InputBinding.FromSecret(string.Empty, new SecretReference("secret/checkout", "password", null));

        // When
        var input = blueprint.AddDraftInput(EmptyDraft(blueprint).Id,
            null,
            new InputDeclaration("database", """{"type":"object"}""", Bindings: [secret]), null);

        // Then
        Assert.IsInstanceOfType<SecretExpression>(Assert.IsInstanceOfType<DeclaredValue.Leaf>(input.ClosedValue).Expression);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.AddDraftInput(EmptyDraft(blueprint, "2.0.0").Id,
            null,
            new InputDeclaration("password", """{"type":"string"}""", Bindings: [secret]), null));
    }

    // Why: a secret's path is a template, and a hole naming what the blueprint may not read would resolve in no run —
    // refused when the row is written, as any template's is.
    [TestMethod]
    public void ASecretsPath_ReadsOnlyWhatTheVocabularyHolds()
    {
        var blueprint = CreateBlueprint();
        var secret = InputBinding.FromSecret(string.Empty, new SecretReference("secret/{{ resource.name }}", "password", null));

        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.AddDraftInput(EmptyDraft(blueprint).Id,
            null,
            new InputDeclaration("database", Bindings: [secret]), null));
    }

    // Why: a member-by-member answer is what lets `image` take its repository and digest from two reads.
    [TestMethod]
    public void MemberAnswers_ReadAsOneObject()
    {
        var input = Declare.Inputs(Declare.Members("image", null,
            ("repository", "artifact.repository"), ("digest", "artifact.digest"))).Single();

        var value = (DeclaredValue.Composite)input.Value!;

        Assert.AreSequenceEqual(["repository", "digest"], value.Members.Keys.ToList(), SequenceOrder.InAnyOrder);
        Assert.IsEmpty(input.Providers);
    }

    // Why: a spec version is environment-agnostic, so a literal over a value read per environment is refused —
    // unless the type closes the values it may take, when the platform reinterprets it per environment.
    [TestMethod]
    public void AnEnvironmentRead_IsBound_UnlessTheTypeClosesItsValues()
    {
        var open = Declare.Inputs(new InputDeclaration("host",
            Bindings: [InputBinding.Read("", "environment.outputs.host").WithProvider(InputProvider.Spec)])).Single();

        var closed = Declare.Inputs(new InputDeclaration("size", """{"enum":["small","large"]}""",
            Bindings: [InputBinding.Read("", "environment.outputs.tier").WithProvider(InputProvider.Spec)])).Single();

        Assert.HasCount(1, open.EnvironmentBoundPaths());
        Assert.IsEmpty(closed.EnvironmentBoundPaths());
    }

    // Why: the slot level's rows belong to it, and dropping the slot level must not leave rows nothing runs.
    [TestMethod]
    public void DroppingTheSlotLevel_DropsItsInputs()
    {
        // Given
        var blueprint = CreateEnvironmentBlueprint();
        var draft = EmptyDraft(blueprint);
        var noSlotLevel = () => blueprint.AddDraftInput(draft.Id,
            EnvironmentLevel.Slot,
            Declare.SuppliedBy(InputProvider.Environment, "cidr"), null);
        Assert.ThrowsExactly<OrchestratorDomainException>(noSlotLevel);

        blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Slot, GitSource("slot"), null);
        Found(blueprint, draft, GitSource("slot"));
        blueprint.AddDraftInput(draft.Id,
            EnvironmentLevel.Slot,
            Declare.SuppliedBy(InputProvider.Environment, "cidr"), null);

        // When
        blueprint.UpdateDraftComposition(draft.Id, keepSlotLevel: false, null, [], null);

        // Then
        Assert.IsNull(draft.SlotTool);
        Assert.IsEmpty(draft.InputsAt(EnvironmentLevel.Slot));
    }

    // ── Outputs ──

    // Why: a sensitive output is a reference to the secret it lives in; a sensitivity said beside the source could
    // disagree with it, and a password read from a template would reach a run's record and every consumer's inputs.
    [TestMethod]
    public void WhetherAnOutputIsSensitive_IsSaidByItsSource()
    {
        // Given / When
        var secret = new OutputDefinition("password", source: new SecretOutput("{{ release.name }}-db", "password"));
        var template = new OutputDefinition("host", source: new TemplateOutput("{{ release.name }}.example.com"));

        // Then
        Assert.IsTrue(secret.Sensitive);
        Assert.IsFalse(template.Sensitive);
    }

    // Why: a chart publishes nothing of its own, and a module reads nothing after its apply. Accepted when written and
    // refused only at publish, an author learnt that an output fills from nowhere only once the whole draft was done.
    [TestMethod]
    public void AnOutputThatDoesNotFitItsLevelsTool_IsRefusedWhenWritten()
    {
        // Given
        var chart = CreateBlueprint(BlueprintToolType.Helm);
        var chartDraft = chart.DraftNewVersion("1.0.0", GitSource(), new HelmTool(version: "3.15.0"), null, null);
        var module = CreateBlueprint(BlueprintToolType.Terraform);
        var moduleDraft = module.DraftNewVersion("1.0.0", GitSource(), new TerraformTool(version: "1.9.5"), null, null);

        // When
        var own = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => chart.AddDraftOutput(chartDraft.Id, null, new OutputDeclaration("host"), null));
        var read = Assert.ThrowsExactly<OrchestratorDomainException>(() => module.AddDraftOutput(
            moduleDraft.Id, null, new OutputDeclaration("host", Source: new TemplateOutput("{{ component.name }}")), null));

        // Then
        Assert.Contains("Helm produces no outputs of its own", own.Message);
        Assert.Contains("Terraform publishes its outputs itself", read.Message);
    }

    // Why: Helm publishes nothing a consumer could read, so an output it declares and does not map is one nothing
    // will ever fill — refused at publish, because the tool may still change before then.
    [TestMethod]
    public void AHelmVersionWithAnUnmappedOutput_CannotBePublished()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = blueprint.DraftNewVersion(
            "1.0.0", GitSource(), new HelmTool(version: "3.15.0"), null, null,
            outputs: [new OutputDeclaration("host")]);
        Found(blueprint, draft, GitSource());
        blueprint.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.Available, null, "sha256:found", DateTimeOffset.UtcNow);

        // When
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.IsInstanceOfType<OwnOutput>(draft.OutputsAt(null).Single().Source);
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // ── The vocabulary an editor offers ──

    // Why: the picker offers exactly these names, so one the resolver would refuse is a field that lies.
    [TestMethod]
    public void EveryNameTheVocabularyOffers_IsOneTheServerAccepts()
    {
        var offered =
            from type in Enum.GetValues<BlueprintType>()
            from level in LevelsOf(type)
            from entry in ValueVocabulary.For(type, level)
            select entry.Name;

        foreach (var name in offered.Distinct())
        {
            if (name.StartsWith("derived:", StringComparison.Ordinal))
            {
                Assert.IsTrue(ValueVocabulary.IsDerivation(name["derived:".Length..]), name);
                continue;
            }

            var written = name.Replace("<key>", "region").Replace("<name>", "tier");
            Assert.IsTrue(ValueVocabulary.TryResolveReference(written, out _, out var error), $"{name}: {error}");
        }
    }

    private static EnvironmentLevel?[] LevelsOf(BlueprintType type) =>
        type == BlueprintType.Environment ? [EnvironmentLevel.Foundation, EnvironmentLevel.Slot] : [null];
}
