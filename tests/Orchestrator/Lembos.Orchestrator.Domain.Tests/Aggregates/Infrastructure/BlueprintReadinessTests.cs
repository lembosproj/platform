using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// Where each section of a blueprint draft stands — the reading publishing refuses from, and the one the version
/// page shows before anyone presses Publish (ADR017).
/// </summary>
[TestClass]
public class BlueprintReadinessTests
{
    private static ComponentBlueprint CreateBlueprint(BlueprintToolType tool = BlueprintToolType.Helm) =>
        new(QualifiedName.In("platform", "web-service"), tool, Guid.CreateVersion7(), null, null);

    private static readonly TargetKey Aws = TargetKey.Parse("aws");

    private static BlueprintArtifactSource Source() =>
        new GitSource("https://github.com/acme/charts", "v1.0.0", "web-service");

    private static BlueprintVersion Draft(
        WorkloadBlueprint blueprint,
        BlueprintTool? tool = null,
        IEnumerable<InputDeclaration>? inputs = null,
        params OutputDeclaration[] outputs) =>
        blueprint.DraftNewVersion("1.0.0", Source(), tool, null, null, inputs: inputs, outputs: outputs);

    private static void Found(Blueprint blueprint, BlueprintVersion version) =>
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:abc", DateTimeOffset.UtcNow);

    private static ReadinessItem Section(Blueprint blueprint, BlueprintVersion version, string section) =>
        blueprint.ReadinessOf(version).Sections.Single(item => item.Section == section);

    private static OutputDeclaration Templated(string name) =>
        new(name, Source: new TemplateOutput("{{ release.name }}"));

    // Why: the confusion the stepped builder had — an unchecked source shown as a failure. A check that has not
    // answered is waiting on the platform, and saying it is wrong sends an author looking for a mistake.
    [TestMethod]
    public void AnArtifactBeingChecked_IsPending_AndWithholdsPublishing()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint, new HelmTool(version: "3.16.2"));

        // When
        var artifact = Section(blueprint, draft, BlueprintSections.Artifact);

        // Then
        Assert.AreEqual(ReadinessStatus.Pending, artifact.Status);
        Assert.IsTrue(blueprint.ReadinessOf(draft).Withholds);
    }

    [TestMethod]
    public void ADraftWithNoSource_IsBlocked()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = blueprint.DraftNewVersion("1.0.0", copyFrom: null, null, null);

        // When
        var artifact = Section(blueprint, draft, BlueprintSections.Artifact);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, artifact.Status);
        Assert.Contains("No source yet", artifact.Note);
    }

    // Why: Helm publishes nothing itself, so an output that names no mapping is one nothing will ever fill.
    [TestMethod]
    public void AHelmOutputWithNoMapping_IsBlocked_AndNamed()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint, new HelmTool(version: "3.16.2"), outputs: new OutputDeclaration("host"));
        Found(blueprint, draft);

        // When
        var outputs = Section(blueprint, draft, BlueprintSections.Outputs);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, outputs.Status);
        Assert.Contains("'host'", outputs.Note);
    }

    // Why: an unpinned tool is legal and costs reproducibility — worth saying, not worth standing in the way of.
    [TestMethod]
    public void AnUnpinnedTool_IsACaution_AndDoesNotWithhold()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(state: new S3State(Aws)));
        Found(blueprint, draft);

        // When
        var readiness = blueprint.ReadinessOf(draft);

        // Then
        Assert.AreEqual(ReadinessStatus.Caution, readiness.Sections.Single(item => item.Section == BlueprintSections.Applying).Status);
        Assert.IsFalse(readiness.Withholds);
    }

    // Why: taking the level down would take the record of what it built with it — and nothing would say what stands.
    [TestMethod]
    public void StateKeptInTheClusterItsOwnBlueprintBuilds_IsBlocked()
    {
        // Given
        var blueprint = new EnvironmentBlueprint(
            QualifiedName.In("platform", "aws-eks"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);
        var builds = new BlueprintComposition(null, [Eks()]);
        var inItsCluster = blueprint.DraftNewVersion(
            "1.0.0", Source(), new TerraformTool(state: new KubernetesState(TargetKey.Cluster)), null, null, builds);
        var withLembos = blueprint.DraftNewVersion("1.1.0", Source(), new TerraformTool(), null, null, builds);

        // When
        var applying = Section(blueprint, inItsCluster, BlueprintSections.Applying);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, applying.Status);
        Assert.Contains("this blueprint builds", applying.Note);
        Assert.AreNotEqual(ReadinessStatus.Blocked, Section(blueprint, withLembos, BlueprintSections.Applying).Status);
    }

    // Why: a module reaching no target whose state Lembos keeps runs under none, so a target.* it reads resolves to
    // nothing in every run — a publish that says so beats a module that silently gets nulls.
    [TestMethod]
    public void ALevelReachingNoTarget_ThatReadsTheTarget_IsBlocked()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(
            blueprint,
            new TerraformTool(version: "1.9.8", providers: new ProvidersRead(Source().ToString(), "sha256:abc", [ProviderRequirement.For("random", "hashicorp/random")])),
            [new InputDeclaration("account", Bindings: [InputBinding.Read(string.Empty, "target.name")])]);

        // When
        var inputs = Section(blueprint, draft, BlueprintSections.Inputs);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, inputs.Status);
        Assert.Contains("reaches no target", inputs.Note);
    }

    private static TargetGeneration Eks() =>
        new(EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster, CredentialMethod.EksIamTokenExchange,
            new Dictionary<string, ValueReference>
            {
                [ConnectionFields.ServerUrl] = Read("environment.outputs.cluster_endpoint"),
                [ConnectionFields.CertificateAuthority] = Read("environment.outputs.cluster_ca"),
                [ConnectionFields.ClusterName] = Read("environment.outputs.cluster_name"),
                [ConnectionFields.Region] = Read("environment.slot.dimensions.region"),
                [ConnectionFields.Namespace] = Read("outputs.namespace")
            });

    private static ValueReference Read(string written) =>
        ValueVocabulary.TryResolveConnectionReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    [TestMethod]
    public void AFoundArtifactAndFittingOutputs_AreReady()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint, new HelmTool(version: "3.16.2"), outputs: Templated("host"));
        Found(blueprint, draft);

        // When
        var readiness = blueprint.ReadinessOf(draft);

        // Then
        Assert.IsTrue(readiness.Sections.All(item => item.Status == ReadinessStatus.Ready));
        Assert.IsFalse(readiness.Withholds);
    }

    // Why: the burden a version puts on every spec author is the measure of how much the blueprint answered, and it
    // is visible while the draft is written rather than when the first spec is.
    [TestMethod]
    public void TheInputsSection_SaysWhatTheSpecIsLeftWith()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint, new HelmTool(version: "3.16.2"),
        [
            new InputDeclaration("replicas", Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Spec)]),
            new InputDeclaration("image",
                Bindings: [InputBinding.Read(string.Empty, "artifact.repository").WithProvider(InputProvider.Spec)])
        ]);

        // When
        var inputs = Section(blueprint, draft, BlueprintSections.Inputs);

        // Then
        Assert.Contains("2 inputs.", inputs.Note);
        Assert.Contains("must supply 1, and may move 1", inputs.Note);
    }

    // Why: a ready note beside a refusal reads as "fine" — once a section has a problem, only the problem is said.
    [TestMethod]
    public void ASectionReadsAsItsWorstItem()
    {
        // Given
        var readiness = new DraftReadiness(
        [
            new ReadinessItem("Outputs", ReadinessStatus.Ready, "2 outputs."),
            new ReadinessItem("Outputs", ReadinessStatus.Blocked, "'a' is wrong."),
            new ReadinessItem("Outputs", ReadinessStatus.Blocked, "'b' is wrong.")
        ]);

        // When
        var outputs = readiness.Sections.Single();

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, outputs.Status);
        Assert.AreEqual("'a' is wrong. 'b' is wrong.", outputs.Note);
    }

    // Why: the property this reading exists for. A band that says ready while publish refuses — or the reverse —
    // is the disagreement moving readiness to the server was meant to end; each case here is one rule.
    [TestMethod]
    public void PublishRefusesExactlyWhenReadinessWithholds()
    {
        var cases = new (string Name, Func<(Blueprint, BlueprintVersion)> Arrange)[]
        {
            ("checked and fitting", () =>
            {
                var blueprint = CreateBlueprint();
                var draft = Draft(blueprint, new HelmTool(version: "3.16.2"), outputs: Templated("host"));
                Found(blueprint, draft);
                return (blueprint, draft);
            }),
            ("unpinned tool", () =>
            {
                var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
                var draft = Draft(blueprint);
                Found(blueprint, draft);
                return (blueprint, draft);
            }),
            ("being checked", () =>
            {
                var blueprint = CreateBlueprint();
                return (blueprint, Draft(blueprint, new HelmTool(version: "3.16.2")));
            }),
            ("no source", () =>
            {
                var blueprint = CreateBlueprint();
                return (blueprint, blueprint.DraftNewVersion("1.0.0", copyFrom: null, null, null));
            }),
            ("not found", () =>
            {
                var blueprint = CreateBlueprint();
                var draft = Draft(blueprint, new HelmTool(version: "3.16.2"));
                blueprint.RecordVersionAvailability(
                    draft.Id, BlueprintVersionAvailability.NotFound, "no such tag", null, DateTimeOffset.UtcNow);
                return (blueprint, draft);
            }),
            ("unmapped Helm output", () =>
            {
                var blueprint = CreateBlueprint();
                var draft = Draft(blueprint, new HelmTool(version: "3.16.2"), outputs: new OutputDeclaration("host"));
                Found(blueprint, draft);
                return (blueprint, draft);
            })
        };

        foreach (var (name, arrange) in cases)
        {
            // Given
            var (blueprint, draft) = arrange();
            var withholds = blueprint.ReadinessOf(draft).Withholds;

            // When
            var refused = false;
            try
            {
                blueprint.PublishVersion(draft.Id, null);
            }
            catch (OrchestratorDomainException)
            {
                refused = true;
            }

            // Then
            Assert.AreEqual(withholds, refused, $"'{name}': readiness and publish disagree.");
        }
    }

    // Why: a refusal that named only the first problem sent an author round the loop once per problem.
    [TestMethod]
    public void ARefusal_NamesEveryBlockedItemBeforeAnyPendingOne()
    {
        // Given
        var readiness = new DraftReadiness(
        [
            new ReadinessItem("The artifact", ReadinessStatus.Pending, "Being checked."),
            new ReadinessItem("Outputs", ReadinessStatus.Blocked, "'host' says nowhere it is read from.")
        ]);

        // When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => readiness.EnsurePublishable("Version '1.0.0'"));

        // Then
        Assert.IsLessThan(refusal.Message.IndexOf("The artifact", StringComparison.Ordinal),
            refusal.Message.IndexOf("Outputs", StringComparison.Ordinal));
    }

    // ── The providers a module needs (ADR011) ──

    private static ProvidersRead Read(BlueprintVersion version, params ProviderRequirement[] requirements) =>
        new(version.Tool.Source!.ToString(), "sha256:abc", requirements);

    // Why: a provider nothing the platform reaches can configure would reach the plan unconfigured, after an
    // environment or a spec had already pinned the version — so the version is refused, with what is supported.
    [TestMethod]
    public void AProviderNoTargetConfigures_IsBlocked_NamingWhatIsConfigured()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8"));
        Found(blueprint, draft);

        // When
        blueprint.RecordDraftProviders(
            draft.Id, level: null, Read(draft, ProviderRequirement.For("aws", "hashicorp/aws"), ProviderRequirement.For("acme", "acme/widgets")),
            null);

        // Then
        var providers = Section(blueprint, draft, BlueprintSections.Providers);
        Assert.AreEqual(ReadinessStatus.Blocked, providers.Status);
        Assert.Contains("'acme' is acme/widgets", providers.Note);
        Assert.Contains("hashicorp/aws", providers.Note);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.PublishVersion(draft.Id, null));
    }

    // Why: azurerm takes no tags for every resource, so a module that does not pass the instance's marks on leaves
    // nothing in Azure saying which instance made a resource. A caution, so modules written before stay publishable.
    [TestMethod]
    public void AnAzurermModuleNotGivenTheMarks_IsACaution_AndOneGivenThem_IsReady()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8"));
        Found(blueprint, draft);
        blueprint.RecordDraftProviders(draft.Id, level: null, Read(draft, ProviderRequirement.For("azurerm", "hashicorp/azurerm")), null);

        // When
        var unmarked = Section(blueprint, draft, BlueprintSections.Providers);
        blueprint.AddDraftInput(draft.Id, null, Declare.Reads("tags", BlueprintVersion.InstanceMarks), null);
        var marked = Section(blueprint, draft, BlueprintSections.Providers);

        // Then
        Assert.AreEqual(ReadinessStatus.Caution, unmarked.Status);
        Assert.Contains("instance.marks", unmarked.Note);
        Assert.AreEqual(ReadinessStatus.Ready, marked.Status);
    }

    [TestMethod]
    public void ProvidersEveryTargetOrNothingConfigures_AreReady()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8"));
        Found(blueprint, draft);

        // When
        blueprint.RecordDraftProviders(
            draft.Id,
            level: null,
            Read(draft,
                ProviderRequirement.For("aws", "registry.opentofu.org/hashicorp/aws"),
                ProviderRequirement.For("aws", "hashicorp/aws", "dns"),
                ProviderRequirement.For("random", "random")),
            null);

        // Then
        var providers = Section(blueprint, draft, BlueprintSections.Providers);
        Assert.AreEqual(ReadinessStatus.Ready, providers.Status);
        Assert.Contains("aws, aws.dns, random", providers.Note);
        Assert.AreEqual("hashicorp/aws", ((ProvidersRead)draft.ProvidersAt(level: null)!).Requirements[0].Source);
    }

    // Why: a version is pinned with the providers its runs resolve. Read from a source the level has since moved off,
    // they describe another module, and publishing waits for the reading of this one.
    [TestMethod]
    public void ProvidersReadFromAnotherSource_ArePending_AndWithholdPublishing()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8"));
        Found(blueprint, draft);

        // When
        blueprint.RecordDraftProviders(
            draft.Id,
            level: null,
            new ProvidersRead("git:https://github.com/acme/elsewhere@v0", "sha256:old", []),
            null);

        // Then
        Assert.AreEqual(ReadinessStatus.Pending, Section(blueprint, draft, BlueprintSections.Providers).Status);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => blueprint.PublishVersion(draft.Id, null));
    }

    // Why: a module nobody has read yet is what every draft was before modules were read for providers. Refusing it
    // would strand them; what it needs surfaces at its first run, as it always did.
    [TestMethod]
    public void ProvidersNotReadYet_AreACaution_NotARefusal()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8", state: new S3State(Aws)));
        Found(blueprint, draft);

        // When / Then
        Assert.AreEqual(ReadinessStatus.Caution, Section(blueprint, draft, BlueprintSections.Providers).Status);
        blueprint.PublishVersion(draft.Id, null);
    }

    // Why: a chart reaches its cluster alone; a providers section on it would ask an author about nothing.
    [TestMethod]
    public void AChart_HasNoProvidersSection()
    {
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint, new HelmTool(version: "3.16.2"));

        Assert.IsFalse(blueprint.ReadinessOf(draft).Sections.Any(item => item.Section == BlueprintSections.Providers));
    }

    // Why: a published version's providers were frozen with it; a late reading must not move what its pins resolve.
    [TestMethod]
    public void AReadingOfAPublishedVersion_RecordsNothing()
    {
        // Given
        var blueprint = CreateBlueprint(tool: BlueprintToolType.Terraform);
        var draft = Draft(blueprint, new TerraformTool(version: "1.9.8", state: new S3State(Aws)));
        Found(blueprint, draft);
        blueprint.PublishVersion(draft.Id, null);

        // When
        var recorded = blueprint.RecordDraftProviders(
            draft.Id, level: null, Read(draft, ProviderRequirement.For("aws", "hashicorp/aws")), null);

        // Then
        Assert.IsFalse(recorded);
        Assert.IsNull(draft.ProvidersAt(level: null));
    }

    [TestMethod]
    public void AProviderNameThatIsNotATerraformName_IsRefused()
    {
        var requirement = () => ProviderRequirement.For("aws dns", "hashicorp/aws");

        Assert.Contains("not a Terraform name", Assert.ThrowsExactly<OrchestratorDomainException>(requirement).Message);
    }
}
