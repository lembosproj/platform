using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A level's tool says what it runs under and what it needs of an environment — the module where it keeps its state and
/// the providers it was read to reach, a chart the cluster it installs into (ADR011).
/// </summary>
[TestClass]
public class BlueprintToolTests
{
    private static ProvidersRead Reading(params ProviderRequirement[] requirements) =>
        new("git::https://github.com/acme/modules//network?ref=v1", "sha256:abc", requirements);

    private static BlueprintArtifactSource Source(string reference) =>
        new GitSource("https://github.com/acme/modules", reference, "network");

    // Why: the state key and the module's providers are two lists an environment must answer, and answering one key
    // twice — or a provider that takes no credential at all — would put a refusal on a publish that has nothing wrong.
    [TestMethod]
    public void AModuleNeeds_ItsStateKey_AndEachCredentialedProvider_Once()
    {
        // Given
        var module = new TerraformTool(version: "1.9.8", providers: Reading(
                ProviderRequirement.For("aws", "hashicorp/aws"),
                ProviderRequirement.For("aws", "hashicorp/aws", "dns"),
                ProviderRequirement.For("random", "hashicorp/random")), state: new S3State(TargetKey.Parse("aws")));

        // When
        var needs = module.Needs.Select(key => key.ToString()).ToList();

        // Then
        Assert.AreEqual(TargetKey.Parse("aws"), module.RunsUnder);
        Assert.AreSequenceEqual(["aws", "aws.dns"], needs);
        Assert.AreEqual("keeps its state under aws", module.Needing(TargetKey.Parse("aws")));
        Assert.AreEqual("calls a module that needs aws.dns", module.Needing(TargetKey.Parse("aws.dns")));
    }

    // Why: a provider the module configures itself is handed nothing, so asking an environment for a target for it
    // would refuse a publish over a key no run would use.
    [TestMethod]
    public void AProviderTheModuleConfiguresItself_NeedsNoKey()
    {
        var module = new TerraformTool(version: "1.9.8", providers: Reading(
                ProviderRequirement.For("aws", "hashicorp/aws"),
                ProviderRequirement.For("kubernetes", "hashicorp/kubernetes", configuredByModule: true)), state: new S3State(TargetKey.Parse("aws")));

        Assert.AreSequenceEqual(["aws"], module.Needs.Select(key => key.ToString()).ToList());
        Assert.IsInstanceOfType<ModuleConfiguredProviderRequirement>(((ProvidersRead)module.Providers!).Requirements[1]);
    }

    [TestMethod]
    public void AChart_RunsUnderItsCluster_AndNeedsNothingElse()
    {
        var chart = new HelmTool(version: "3.16.2");

        Assert.AreEqual(TargetKey.Cluster, chart.RunsUnder);
        Assert.AreSequenceEqual([TargetKey.Cluster], chart.Needs.ToList());
    }

    // Why: a level whose author said nothing has nowhere else to keep its state, and a module building in several accounts
    // should not have to pick one to hold the record of all of them.
    [TestMethod]
    public void ALevelThatSaysNothing_HasItsStateKeptByLembos_AndRunsUnderItsModulesFirstTarget()
    {
        // Given
        var module = new TerraformTool(version: "1.9.8", providers: Reading(
                ProviderRequirement.For("kubernetes", "hashicorp/kubernetes"),
                ProviderRequirement.For("aws", "hashicorp/aws", "network"),
                ProviderRequirement.For("aws", "hashicorp/aws")));

        // Then
        Assert.AreEqual(TerraformState.Platform, module.State);
        Assert.AreEqual(TargetKey.Parse("aws"), module.RunsUnder);
        Assert.AreSequenceEqual(["kubernetes", "aws.network", "aws"], module.Needs.Select(key => key.ToString()).ToList());
        Assert.AreEqual("Terraform 1.9.8", module.Applied);
    }

    // Why: a module that reaches nothing and whose state Lembos keeps has no account to open a session on; asking an
    // environment for one would refuse a run that needs nothing.
    [TestMethod]
    public void AModuleReachingNothing_WithStateKeptByLembos_RunsUnderNoTarget()
    {
        var module = new TerraformTool(version: "1.9.8", providers: Reading(ProviderRequirement.For("random", "hashicorp/random")));

        Assert.IsNull(module.RunsUnder);
        Assert.IsEmpty(module.Needs);
    }

    [TestMethod]
    public void AChartGivenAPlaceForState_IsRefused()
    {
        var chart = () => new ToolChoice(BlueprintToolType.Helm, "3.16.2", TerraformState.Platform);

        Assert.ThrowsExactly<OrchestratorDomainException>(chart);
    }

    // Why: what a module needs did not change because its author pinned another build, and a pin says where its state
    // lives as the sheet showed it.
    [TestMethod]
    public void AnotherPin_KeepsTheReading_AndSaysItsOwnState()
    {
        // Given
        var reading = Reading(ProviderRequirement.For("aws", "hashicorp/aws"));
        var before = new TerraformTool(version: "1.9.8", providers: reading, state: new S3State(TargetKey.Parse("aws")));

        // When
        var moved = (TerraformTool)before.AppliedAs(
            new ToolChoice(BlueprintToolType.Terraform, "1.10.0", new S3State(TargetKey.Parse("aws.state"))));

        // Then
        Assert.AreEqual(reading, moved.Providers);
        Assert.AreEqual("1.10.0", moved.Version);
        Assert.AreEqual(new S3State(TargetKey.Parse("aws.state")), moved.State);
    }

    // Why: Terraform and OpenTofu read one module the same way, so moving a level between them keeps what was read off
    // it and what its drift check leaves out; reading them again would leave the level unready for no change at all.
    [TestMethod]
    [DataRow(BlueprintToolType.Terraform, BlueprintToolType.OpenTofu)]
    [DataRow(BlueprintToolType.OpenTofu, BlueprintToolType.Terraform)]
    public void AModuleMovedToTheOtherModuleTool_KeepsItsReadingAndDriftRules(BlueprintToolType from, BlueprintToolType to)
    {
        // Given
        var reading = Reading(ProviderRequirement.For("aws", "hashicorp/aws"));
        IReadOnlyList<ResourceDriftIgnore> ignores = [new ResourceDriftIgnore("aws_autoscaling_group", null, ["desired_capacity"])];
        var before = ((ModuleTool)BlueprintTool.For(new ToolChoice(from, State: new S3State(TargetKey.Parse("aws")))))
            .WithProviders(reading)
            .IgnoringInDrift(ignores);

        // When
        var moved = (ModuleTool)before.AppliedAs(new ToolChoice(to, "1.13.9", new S3State(TargetKey.Parse("aws"))));

        // Then
        Assert.AreEqual(to, moved.Type);
        Assert.AreEqual(reading, moved.Providers);
        Assert.AreSequenceEqual(ignores, moved.DriftIgnores);
        Assert.AreEqual(new S3State(TargetKey.Parse("aws")), moved.State);
    }

    // Why: a chart has no state and no providers; a module moved to Helm keeps its contract and nothing a chart cannot
    // hold.
    [TestMethod]
    public void AModuleMovedToHelm_KeepsOnlyItsContract()
    {
        // Given
        var before = new OpenTofuTool(version: "1.13.9", providers: Reading(ProviderRequirement.For("aws", "hashicorp/aws")));

        // When
        var moved = before.AppliedAs(new ToolChoice(BlueprintToolType.Helm, "3.22.1"));

        // Then
        Assert.IsInstanceOfType<HelmTool>(moved);
    }

    // Why: moving a level's state is said, never implied — unpinning a level says nothing of state, and keeping what it
    // had is what keeps that edit from orphaning everything the level built.
    [TestMethod]
    public void ALevelSetBackToItsDefault_KeepsWhereItsStateLives()
    {
        // Given
        var before = new TerraformTool(version: "1.9.8", providers: Reading(), state: new S3State(TargetKey.Parse("aws")));

        // When
        var unpinned = (TerraformTool)before.Unpinned(BlueprintToolType.Terraform);

        // Then
        Assert.IsNull(unpinned.Version);
        Assert.AreEqual(before.State, unpinned.State);
        Assert.AreEqual(before.Providers, unpinned.Providers);
    }

    // Why: a new source for a level is a new artifact applied the same way — losing where its state lives would run it
    // against empty state, and the reading stays, saying what it was read from, until the next check reads the new one.
    [TestMethod]
    public void ANewSource_KeepsHowTheLevelIsApplied()
    {
        // Given
        var before = new TerraformTool(
            Source("v1"), "1.9.8", Reading(ProviderRequirement.For("aws", "hashicorp/aws")), new S3State(TargetKey.Parse("aws")));

        // When
        var moved = (TerraformTool)before.From(Source("v2"));

        // Then
        Assert.AreEqual(Source("v2"), moved.Source);
        Assert.AreEqual("1.9.8", moved.Version);
        Assert.AreEqual(before.State, moved.State);
        Assert.AreEqual(before.Providers, moved.Providers);
    }

    // Why: the content hash is built from what the level says, and both its artifact and where its state lives change
    // what every run does.
    [TestMethod]
    public void TheArtifactAndWhereStateLives_ArePartOfWhatTheLevelSays()
    {
        Assert.AreEqual(
            "Terraform 1.9.8, state in S3 under aws, locked in lembos-tfstate-locks",
            new TerraformTool(version: "1.9.8", state: new S3State(TargetKey.Parse("aws"))).Applied);
        Assert.AreEqual("Helm", new HelmTool(version: null).Applied);
        Assert.AreNotEqual(
            new HelmTool(Source("v1")).ToString(), new HelmTool(Source("v2")).ToString());
    }

    // ── What a drift check leaves out ──

    // Why: a field is named as the drift report names it, a JSON pointer, so a path copied from a report fits; one
    // written another way would match no field, and the check would go on reporting what the author meant to leave out.
    [TestMethod]
    [DataRow("spec.replicas")]
    [DataRow("/spec//replicas")]
    [DataRow("/metadata/annotations/a~2b")]
    public void AFieldNotWrittenAsAJsonPointer_IsRefused(string path)
    {
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(() => new ObjectDriftIgnore("Deployment", null, [path]));

        Assert.Contains("JSON pointer", refused.Message);
    }

    // Why: a rule with no field, a kind written as no kind is, or two rules for one object would each leave a reader
    // unsure what is left out — and two rules could disagree.
    [TestMethod]
    public void ARuleWithNoField_ANameThatIsNoName_OrTwoRulesForOneObject_AreRefused()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ObjectDriftIgnore("Deployment", null, []));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ObjectDriftIgnore("apps/Deployment", null, ["/spec/replicas"]));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ObjectDriftIgnore("Deployment", "Web", ["/spec/replicas"]));

        var twice = Assert.ThrowsExactly<OrchestratorDomainException>(() => new HelmTool(driftIgnores:
        [
            new ObjectDriftIgnore("Deployment", "web", ["/spec/replicas"]),
            new ObjectDriftIgnore("Deployment", "web", ["/metadata/labels/build"])
        ]));
        Assert.Contains("Deployment 'web'", twice.Message);
    }

    // Why: a rule without a name is about every object of its kind; one with a name about that object alone. Read the
    // other way, a rule for one Deployment would hide drift on every other.
    [TestMethod]
    public void ARule_CoversEveryObjectOfItsKind_OrTheOneItNames()
    {
        var every = new ObjectDriftIgnore("Deployment", null, ["/spec/replicas", "/spec/replicas"]);
        var one = new ObjectDriftIgnore("Deployment", "web", ["/spec/replicas"]);

        Assert.IsTrue(every.Covers("Deployment", "api"));
        Assert.IsTrue(one.Covers("Deployment", "web"));
        Assert.IsFalse(one.Covers("Deployment", "api"));
        Assert.IsFalse(every.Covers("StatefulSet", "api"));
        Assert.HasCount(1, every.Paths);
    }

    // Why: what a chart's check leaves out is part of what the version says, so a version that changed it is not the
    // same content; and pinning another helm keeps it, as it keeps a module's reading.
    [TestMethod]
    public void WhatAChartLeavesOut_IsPartOfItsContent_AndSurvivesAnotherPin()
    {
        // Given
        var chart = new HelmTool(Source("v1"), "3.16.2", [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])]);

        // When
        var repinned = chart.AppliedAs(new ToolChoice(BlueprintToolType.Helm, "3.17.0"));

        // Then
        Assert.AreSequenceEqual(chart.DriftIgnores.ToList(), ((HelmTool)repinned).DriftIgnores.ToList());
        Assert.Contains("drift leaves out Deployment /spec/replicas", chart.ToString());
        Assert.AreNotEqual(new HelmTool(Source("v1"), "3.16.2"), chart);
        Assert.AreEqual(new HelmTool(Source("v1"), "3.16.2", [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])]), chart);
    }
    // Why: a module's rule is written as its author writes ignore_changes and as the drift report names a resource, so
    // what is copied from either fits; written another way it would match nothing, and the check would go on counting
    // what the author meant to leave out.
    [TestMethod]
    [DataRow("aws_autoscaling_group", null, "/desired_capacity", "is not an attribute")]
    [DataRow("aws_autoscaling_group", null, "tags_all[team]", "is not an attribute")]
    [DataRow("aws_autoscaling_group", null, "tags_all.[\"team\"]", "is not an attribute")]
    [DataRow("aws autoscaling group", null, "desired_capacity", "is not a resource type")]
    [DataRow("aws_autoscaling_group", "aws_autoscaling_group", "desired_capacity", "is not a resource's address")]
    [DataRow("aws_autoscaling_group", "data.aws_autoscaling_group.web", "desired_capacity", "is not a resource's address")]
    [DataRow("aws_autoscaling_group", "module.app.aws_instance.web", "desired_capacity", "is of type aws_instance")]
    public void AResourceRuleNotWrittenAsTheModuleWritesIt_IsRefused(string type, string? address, string attribute, string said)
    {
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(() => new ResourceDriftIgnore(type, address, [attribute]));

        Assert.Contains(said, refused.Message);
    }

    // Why: the forms a module's author meets — a nested module with its key, a map key with a slash or a dot, a list's
    // item then a member — must all be taken, or a rule for a real resource could not be written at all.
    [TestMethod]
    public void AResourceRule_TakesAddressesAndAttributesAsTheModuleWritesThem()
    {
        var rule = new ResourceDriftIgnore(
            "aws_autoscaling_group", "module.app[\"eu\"].aws_autoscaling_group.web[0]",
            ["desired_capacity", "tags_all[\"kubernetes.io/role\"]", "ebs_block_device[0].volume_size", "desired_capacity"]);

        Assert.AreEqual("module.app[\"eu\"].aws_autoscaling_group.web[0]", rule.Said);
        Assert.HasCount(3, rule.Attributes);
        Assert.AreEqual("every aws_autoscaling_group", new ResourceDriftIgnore("aws_autoscaling_group", " ", ["desired_capacity"]).Said);

        var twice = Assert.ThrowsExactly<OrchestratorDomainException>(() => new TerraformTool(driftIgnores:
        [
            new ResourceDriftIgnore("aws_autoscaling_group", null, ["desired_capacity"]),
            new ResourceDriftIgnore("aws_autoscaling_group", null, ["max_size"])
        ]));
        Assert.Contains("every aws_autoscaling_group", twice.Message);
    }

    // Why: what a module's check leaves out is part of what the version says, so a version that changed it is not the
    // same content; and pinning another build, reading the module again or pointing at another source each keep it, as
    // none of them is the author changing what is counted.
    [TestMethod]
    public void WhatAModuleLeavesOut_IsPartOfItsContent_AndSurvivesAPinAReadingAndASource()
    {
        // Given
        IReadOnlyList<ResourceDriftIgnore> ignores = [new ResourceDriftIgnore("aws_autoscaling_group", null, ["desired_capacity"])];
        var module = new TerraformTool(Source("v1"), "1.9.8", driftIgnores: ignores);

        // When
        var repinned = (TerraformTool)module.AppliedAs(new ToolChoice(BlueprintToolType.Terraform, "1.10.0"));
        var read = module.WithProviders(Reading());
        var moved = (TerraformTool)module.From(Source("v2"));

        // Then
        Assert.AreSequenceEqual(ignores.ToList(), repinned.DriftIgnores.ToList());
        Assert.AreSequenceEqual(ignores.ToList(), read.DriftIgnores.ToList());
        Assert.AreSequenceEqual(ignores.ToList(), moved.DriftIgnores.ToList());
        Assert.Contains("drift leaves out aws_autoscaling_group desired_capacity", module.ToString());
        Assert.AreNotEqual(new TerraformTool(Source("v1"), "1.9.8"), module);
        Assert.AreEqual(new TerraformTool(Source("v1"), "1.9.8", driftIgnores: ignores), module);
    }

    // Why: what a module holds — its state, its providers, its drift rules — and what it works from at an instance are
    // every module tool's, read through the base wherever the tool's own name does not matter. A tool type said to apply
    // modules without a module record and a module context of its own would be treated as a chart, or as nothing, at
    // each of those places.
    [TestMethod]
    public void EachModuleToolType_HasAModuleToolAndAModuleContext_AndNoOtherTypeHasEither()
    {
        var domain = typeof(BlueprintTool).Assembly.GetTypes().Where(type => !type.IsAbstract).ToList();

        foreach (var toolType in Enum.GetValues<BlueprintToolType>())
        {
            var tool = domain.Single(type => typeof(BlueprintTool).IsAssignableFrom(type) && TypeOf(type) == toolType);
            var context = domain.Single(type => typeof(ToolContext).IsAssignableFrom(type) && TypeOf(type) == toolType);

            Assert.AreEqual(toolType.IsModuleTool(), typeof(ModuleTool).IsAssignableFrom(tool), tool.Name);
            Assert.AreEqual(toolType.IsModuleTool(), typeof(ModuleContext).IsAssignableFrom(context), context.Name);
        }
    }

    // Why: a module tool's context is made from the tool, so a module run by one binary is never handed another's.
    [TestMethod]
    public void AModulesContext_IsItsOwnTools()
    {
        // Given
        var module = new TerraformTool(state: new S3State(TargetKey.Parse("aws")));

        // When
        var context = ModuleContext.For(module, "environments/sandbox/foundation", null);

        // Then
        Assert.IsInstanceOfType<TerraformContext>(context);
        Assert.AreEqual(module.State, context.State);
        Assert.AreEqual("environments/sandbox/foundation", context.StateAddress);
    }

    private static BlueprintToolType TypeOf(Type variant) =>
        (BlueprintToolType)variant.GetProperty("Type")!.GetValue(
            System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(variant))!;
}
