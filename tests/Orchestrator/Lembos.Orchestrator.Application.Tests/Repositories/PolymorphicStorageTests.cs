using System.Text.Json;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

/// <summary>
/// Every value with one shape per type is stored as its type and what its constructor takes, and read back through that
/// constructor — one converter for every union (ADR003).
/// </summary>
[TestClass]
public class PolymorphicStorageTests
{
    private const string AppId = "6f1c9a3e-0b7d-4c52-9e8a-2d4b6c8e0f13";

    /// <summary>One of every type of each union, as a sample the store must give back.</summary>
    private static readonly IReadOnlyDictionary<Type, IReadOnlyList<object>> Samples = new Dictionary<Type, IReadOnlyList<object>>
    {
        [typeof(BlueprintTool)] =
        [
            new TerraformTool(
                new OciSource("ghcr.io/acme/modules", "network", "1.0.0", null, "sha256:abc"),
                "1.9.8",
                new ProvidersRead(
                    "oci://ghcr.io/acme/modules/network:1.0.0", "sha256:abc",
                    [ProviderRequirement.For("aws", "hashicorp/aws"), ProviderRequirement.For("aws", "hashicorp/aws", "dns")]),
                new S3State(TargetKey.Parse("aws")),
                driftIgnores:
                [
                    new ResourceDriftIgnore("aws_autoscaling_group", null, ["desired_capacity"]),
                    new ResourceDriftIgnore("aws_s3_bucket", "module.logs[0].aws_s3_bucket.this", ["tags_all[\"team\"]"])
                ]),
            new OpenTofuTool(
                new GitSource("https://github.com/acme/modules", "v2.0.0", "cache"),
                "1.13.9",
                state: new KubernetesState(TargetKey.Parse("kubernetes.ops"), "tfstate"),
                driftIgnores: [new ResourceDriftIgnore("aws_elasticache_replication_group", null, ["user_group_ids"])]),
            new HelmTool(version: "3.16.2"),
            new HelmTool(
                version: "3.16.2",
                driftIgnores:
                [
                    new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"]),
                    new ObjectDriftIgnore("ConfigMap", "settings", ["/data/build", "/metadata/annotations/ci.example.com~1run"])
                ])
        ],
        [typeof(BlueprintArtifactSource)] =
        [
            new GitSource("https://github.com/acme/infra", "v1.4.0", "modules/network", "sha256:abc"),
            new GitSource("git@github.com:acme/infra", "main"),
            new OciSource("ghcr.io", "acme/charts/web", "2.3.0"),
            new OciSource("registry.example.com/team", "modules", "1.0.0", "network", "sha256:def")
        ],
        [typeof(DestinationAddress)] =
        [
            new AccountEmailAddress(),
            new EmailAddress("runtime-squad@northwind.example"),
            new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"),
            new SlackChannelAddress("C0CD7UZJ0DV"),
            new TeamsUserAddress("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", "Ada Lovelace"),
            new TeamsChannelAddress("19:a1b2c3@thread.tacv2", "Platform › Alerts")
        ],
        [typeof(PolicyRule)] =
        [
            new PresenceRule(PolicyFact.ArtifactHasSbom, present: false),
            new ComparisonRule(PolicyFact.EnvironmentStage, PolicyComparison.NotEquals, "production", "Not in production."),
            new MembershipRule(PolicyFact.SlotDimension, ["country=DE", "country=AT"], excluded: true),
            new PatternRule(PolicyFact.ArtifactSourceRepository, "github.com/acme/*")
        ],
        [typeof(TerraformState)] =
        [
            new PlatformState(),
            new S3State(TargetKey.Parse("aws.state"), new LockfileLock(), "platform"),
            new KubernetesState(TargetKey.Parse("kubernetes.ops"), "tfstate"),
            new AzureRmState(TargetKey.Parse("azure.state"), "platform"),
            new GcsState(TargetKey.Parse("gcp.state"), "platform")
        ],
        [typeof(S3StateLock)] = [new DynamoTableLock("locks"), new LockfileLock()],
        [typeof(ValueReference)] =
        [
            ValueReference.ToDependency(EntityRef.To("component", Guid.Parse(AppId)), "url"),
            new ArtifactReference("digest"),
            new ContextReference("environment.slot.dimensions.region"),
            new EnvironmentOutputReference("tier"),
            new LevelOutputReference("cluster_endpoint"),
            new ResolvedInputReference("ingress.host")
        ],
        [typeof(OutputSource)] =
        [
            new OwnOutput(sensitive: true),
            new DeclaredOutput(sensitive: false),
            new ReferenceOutput(new ResolvedInputReference("ingress.host")),
            new ReferenceOutput(new ContextReference("release.namespace")),
            new TemplateOutput("{{ release.name }}.{{ release.namespace }}.svc.cluster.local"),
            new SecretOutput("{{ release.name }}-db", "password"),
            new SecretOutput("{{ release.name }}-db"),
            new ExtractOutput("networking.k8s.io/v1", "Ingress", "{{ release.name }}", ".metadata.annotations['a.b/c']")
        ],
        [typeof(ValueExpression)] =
        [
            new LiteralExpression("""{"enabled":true}"""),
            new ReferenceExpression(new EnvironmentOutputReference("tier")),
            new TemplateExpression("{{ component.name }}.example.com"),
            new DerivationExpression("slotDimensions"),
            new SecretExpression(new SecretReference("kv/{{ environment.name }}/db", "password", "3"))
        ],
        [typeof(ToolContext)] =
        [
            new TerraformContext(
                new S3State(TargetKey.Parse("aws")),
                "0f1e2d3c4b5a69788796a5b4c3d2e1f0/eu/slot",
                [new ProviderTarget("aws", "dns", EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.Parse(AppId)), "us-east-1")]),
            new OpenTofuContext(new PlatformState(), "0f1e2d3c4b5a69788796a5b4c3d2e1f0/foundation"),
            new HelmContext("orders", "eu")
        ],
        [typeof(ProviderRequirement)] =
        [
            ProviderRequirement.For("aws", "hashicorp/aws", "dns"),
            ProviderRequirement.For("random", "hashicorp/random"),
            ProviderRequirement.For("kubernetes", "hashicorp/kubernetes", configuredByModule: true),
            ProviderRequirement.For("acme", "acme/widgets")
        ],
        [typeof(ProviderReading)] =
        [
            new ProvidersRead("oci://ghcr.io/acme/modules/network:1.0.0", "sha256:abc", [ProviderRequirement.For("aws", "hashicorp/aws")]),
            new ProvidersUnreadable("oci://ghcr.io/acme/modules/network:1.0.0", "sha256:abc", "no module at that path")
        ],
        [typeof(StepReport)] =
        [
            new ProbeTargetReport(VerificationStatus.Reachable, null),
            new VerifyIdentityReport(VerificationStatus.Reachable, "signed in", "arn:aws:iam::123456789012:role/deployer"),
            new ProbeSourceAccessReport(VerificationStatus.Unauthorized, "403 from github.com"),
            new ReadDirectoryReport(VerificationStatus.Unreachable, "timed out"),
            new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:abc"),
            new ReadInterfaceReport(SourceInterfaceState.Read, null, Inputs: 4, Outputs: 2, Providers: 1),
            new RecordInterfaceReport(Recorded: 1, Batches: 2),
            new ImportInterfaceReport(Imported: true, "Inputs: added engine_version."),
            new ResolveConfigurationReport(
                EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.Parse(AppId)),
                new TerraformContext(new PlatformState(), "0f1e2d3c4b5a69788796a5b4c3d2e1f0/eu/slot", [])),
            new InitReport(),
            new PlanReport(
                HasChanges: true, Add: 2, Change: 1, Destroy: null, Fingerprint: "sha256:plan",
                Changes: [new PlannedChange("aws_s3_bucket.logs", ChangeAction.Replace), new PlannedChange("aws_iam_role.app", ChangeAction.Update)],
                Omitted: 3),
            new RenderReport(),
            new DiffReport(
                HasChanges: true, ObjectsChanged: 1, Fingerprint: "sha256:diff",
                Changes: [new PlannedChange("shop/Deployment/checkout", ChangeAction.Update, new KubernetesObject("apps/v1", "Deployment", "shop", "checkout"))]),
            new ApplyReport([new AppliedChange("aws_s3_bucket.logs", ChangeAction.Create, ChangeOutcome.Done, 3)], Omitted: 1),
            new ReadOutputsReport(
                ["endpoint", "password"], ["password"],
                [new StandingResource("aws_db_instance.main", """{"engine":"postgres"}""", ["password"])], StandingOmitted: 2),
            new UpgradeReport(
                [new AppliedChange("shop/Deployment/checkout", ChangeAction.Update, ChangeOutcome.Done, Kubernetes: new KubernetesObject("apps/v1", "Deployment", "shop", "checkout"))]),
            new ReadStatusReport(
                ["url"], [],
                [
                    new StandingResource(
                        "shop/Secret/checkout", """{"data":{"token":"(sensitive value)"}}""", ["/data/token"],
                        new KubernetesObject("v1", "Secret", "shop", "checkout"))
                ]),
            new AwaitGraceReport(new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero)),
            new DestroyReport([new AppliedChange("aws_s3_bucket.logs", ChangeAction.Delete, ChangeOutcome.NotReached)]),
            new DriftReport(
                [
                    new DriftedResource("aws_iam_role.reader", DriftChange.Gone, []),
                    new DriftedResource(
                        "aws_s3_bucket.logs", DriftChange.Changed, ["acl", "tags"], """{"acl":"private"}""",
                        """{"acl":"public-read"}""", ["tags"])
                ],
                Omitted: 2,
                Unchanged: [new UnchangedResource("aws_kms_key.this", """{"enabled":true}""", ["policy"])],
                UnchangedOmitted: 1),
            new UninstallReport([new AppliedChange("Service/checkout", ChangeAction.Delete, ChangeOutcome.Unfinished, Kubernetes: new KubernetesObject("v1", "Service", null, "checkout"))]),
            new DecommissionReport(StateVersionsDeleted: 2),
            new AwaitEmptyReport(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), Standing: 3),
            new AwaitEmptyReport(Deadline: null, Standing: 0),
            new AwaitQueueReport(Ahead: 2, Busy: 1),
            new AwaitQueueReport(Ahead: 0, Busy: 0, Waited: true),
            new AwaitDestinationReport(ReleaseQueueDiscipline.NewestWins, Behind: null, SupersededBy: Guid.Parse(AppId)),
            new AwaitDestinationReport(Discipline: null),
            new ExitDestinationReport(Deployed: 2, TakenAway: 1),
            new EvaluatePolicyReport(
                [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.PreDeploy],
                [
                    new PolicyEvaluation(
                        Guid.Parse(AppId), Guid.Parse(AppId), "Tagged", PolicyEvaluationPhase.PlanTime, PolicyEnforcement.Warn,
                        "tags.owner is present", PolicyOutcome.Warn, "No owner tag.")
                ]),
            new EvaluatePolicyReport(
                [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.DecommissionTime],
                [
                    new PolicyEvaluation(
                        Guid.Parse(AppId), Guid.Parse(AppId), "Two people", PolicyEvaluationPhase.DecommissionTime,
                        PolicyEnforcement.Enforce, "a second person agrees", PolicyOutcome.Pass, null, requiredApprovals: 2,
                        approverScope: ApproverScope.OwningGroup)
                ],
                new PolicyApprovals(
                    [new ApprovalRequirement(Guid.Parse(AppId), "Two people", 2, ApproverScope.OwningGroup)],
                    [new StepApproval(Guid.Parse(AppId), Guid.Parse(AppId), new DateTimeOffset(2026, 11, 8, 9, 0, 0, TimeSpan.Zero), null)],
                    RejectedById: Guid.Parse(AppId),
                    RejectedBecause: "It destroys the database.",
                    RejectedFor: Guid.Parse(AppId)))
        ]
    };

    private static ValueConverter ConverterFor(Type root) =>
        (ValueConverter)Activator.CreateInstance(typeof(ValueObjectConverters.PolymorphicConverter<>).MakeGenericType(root))!;

    // Why: the round trip below is only as good as its samples; a union or a type added with none would pass it untested.
    [TestMethod]
    public void TheSamples_CoverEveryTypeOfEveryUnion()
    {
        var roots = typeof(ValueExpression).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: true, BaseType: { IsGenericType: true } baseType }
                           && baseType.GetGenericTypeDefinition() == typeof(PolymorphicValueObject<>))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

        Assert.AreSequenceEqual([.. roots], [.. Samples.Keys.Select(root => root.Name).Order(StringComparer.Ordinal)]);

        foreach (var (root, samples) in Samples)
        {
            Assert.AreSequenceEqual(
                [.. ValueObjectConverters.Variants(root).Select(variant => variant.Type.Name).Order(StringComparer.Ordinal)],
                [.. samples.Select(sample => sample.GetType().Name).Distinct().Order(StringComparer.Ordinal)],
                root.Name);
        }
    }

    // Why: a variant the store writes and cannot read again fails every page, run and session that loads its row.
    [TestMethod]
    public void EveryVariant_IsReadBackAsItWasWritten()
    {
        foreach (var (root, samples) in Samples)
        {
            var converter = ConverterFor(root);

            foreach (var sample in samples)
                Assert.AreEqual(sample, converter.ConvertFromProvider(converter.ConvertToProvider(sample)), sample.ToString());
        }
    }

    // Why: what a variant works out — a provider token, the keys a level needs — is the code's to say now; stored, an old
    // answer would be read back beside the rule that replaced it.
    [TestMethod]
    public void WhatAVariantWorksOut_IsNotStored()
    {
        var tool = JsonDocument.Parse((string)ConverterFor(typeof(BlueprintTool))
            .ConvertToProvider(Samples[typeof(BlueprintTool)][0])!).RootElement;

        Assert.AreEqual("type", tool.EnumerateObject().First().Name);
        Assert.IsFalse(tool.TryGetProperty("needs", out _));
        Assert.IsFalse(tool.TryGetProperty("runsUnder", out _));
        Assert.AreEqual("S3", tool.GetProperty("state").GetProperty("type").GetString());
        Assert.AreEqual("AwsAccount", tool.GetProperty("state").GetProperty("key").GetProperty("type").GetString());
        Assert.IsFalse(tool.GetProperty("state").GetProperty("key").TryGetProperty("provider", out _));
    }

    // Why: which case a requirement is, is the source table's to say now. Stored, a provider the platform learns to
    // configure would stay refused until its module was read again.
    [TestMethod]
    public void AProviderRequirement_IsStoredAsTheModuleSaidIt_AndSortedWhenRead()
    {
        var converter = ConverterFor(typeof(ProviderRequirement));
        var stored = JsonDocument.Parse((string)converter.ConvertToProvider(ProviderRequirement.For("aws", "hashicorp/aws", "dns"))!)
            .RootElement;
        var own = JsonDocument.Parse((string)converter.ConvertToProvider(
            ProviderRequirement.For("kubernetes", "hashicorp/kubernetes", configuredByModule: true))!).RootElement;

        Assert.IsFalse(stored.TryGetProperty("type", out _));
        Assert.IsFalse(stored.TryGetProperty("configuredByModule", out _));
        Assert.IsTrue(own.GetProperty("configuredByModule").GetBoolean());
        Assert.IsInstanceOfType<CredentiallessProviderRequirement>(
            converter.ConvertFromProvider("""{"localName":"random","source":"registry.terraform.io/hashicorp/random"}"""));
    }

    // Why: a blueprint's answer is stored inside its tool's record, as its case and what that case holds. Read back as another
    // case, or not at all, an input resolves to something its blueprint never said, or the version fails to load.
    [TestMethod]
    public void ABindingOfEachCase_IsReadBackAsItWasWritten()
    {
        // Given
        InputBinding[] bindings =
        [
            InputBinding.Literal(string.Empty, "3"),
            InputBinding.Read(string.Empty, "environment.outputs.tier").WithProvider(InputProvider.Spec),
            InputBinding.FromTemplate(string.Empty, "{{ component.name }}.example.com"),
            InputBinding.FromDerivation(string.Empty, "slotDimensions"),
            InputBinding.FromSecret(string.Empty, new SecretReference("kv/{{ environment.name }}/db", "password", "3"))
        ];
        var tool = new HelmTool(version: "3.16.2").WithInputs(
            [.. bindings.Select((binding, at) => new InputDefinition($"input{at}", bindings: [binding]))]);
        var converter = ConverterFor(typeof(BlueprintTool));

        // When
        var json = (string)converter.ConvertToProvider(tool)!;
        var stored = (BlueprintTool)converter.ConvertFromProvider(json)!;

        // Then
        Assert.AreSequenceEqual(bindings, [.. stored.Inputs.SelectMany(input => input.Bindings)]);
        Assert.Contains("\"expression\":{\"type\":\"Template\",\"text\":\"{{ component.name }}.example.com\"}", json);
    }

    // Why: a version's slot tool has a column of its own that may stay empty; read through another converter
    // than the version's own, its source, state key or reading would be lost where the version's own kept them.
    [TestMethod]
    public void ASlotTool_IsReadBackAsItWasWritten()
    {
        var converter = new ValueObjectConverters.NullablePolymorphicConverter<BlueprintTool>();
        var slot = (TerraformTool)Samples[typeof(BlueprintTool)][0];

        var stored = (TerraformTool)converter.ConvertFromProvider(converter.ConvertToProvider(slot))!;

        Assert.AreEqual(slot, stored);
        Assert.AreEqual(slot.Source, stored.Source);
        Assert.AreEqual(slot.Providers, stored.Providers);
    }
}
