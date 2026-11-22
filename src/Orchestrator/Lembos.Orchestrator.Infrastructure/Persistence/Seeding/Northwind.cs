using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>Northwind Retail Group: an invented retailer, catalogued the way a real one would be.</summary>
/// <remarks>
/// Small, so a fresh installation plans two environments, not a fleet. Imperfect on purpose, because the Portal shows
/// each of these states: one component is experimental and has no spec, one blueprint has deprecated, withdrawn and
/// staged versions, and one API has a superseded contract. RFC 2606 reserves <c>northwind.example</c>, so a sample
/// address can never receive real mail.
/// </remarks>
public static class Northwind
{
    /// <summary>The namespace the company's own top-level entities live in.</summary>
    public const string Company = "northwind";

    /// <summary>
    /// The root of the group tree, and the marker the seeder checks to decide whether it has already run.
    /// </summary>
    public const string RootGroup = "Northwind Engineering";

    private const string Commerce = "Commerce Tribe";
    private const string Platform = "Platform Group";

    private const string Ordering = "Ordering Squad";
    private const string Checkout = "Checkout Squad";
    private const string Runtime = "Runtime Squad";

    /// <summary>
    /// The squad that owns the platform's own things. It is public because the seeder puts the bootstrap administrator
    /// in it (see ADR006).
    /// </summary>
    public const string PlatformSquad = Runtime;

    /// <summary>
    /// Engineering, two groups below it and three squads below those. Three levels, because the hierarchy is what the
    /// sample shows.
    /// </summary>
    public static readonly SampleCatalog.Group[] Groups =
    [
        new(RootGroup, null, "Everyone who builds and runs Northwind's software."),

        new(Commerce, RootGroup, "Everything between a customer choosing something and paying for it."),
        new(Ordering, Commerce, "Owns the order lifecycle, from placement to hand-off to fulfilment."),
        new(Checkout, Commerce, "Owns the checkout funnel and the basket behind it."),

        new(Platform, RootGroup, "The internal platform the product teams build on."),
        new(Runtime, Platform, "Owns the clusters, the environments, and the blueprints that fill them.")
    ];

    /// <summary>
    /// Five people, unevenly spread: two squads of two beside a squad of one. A roster where every team is the same
    /// size hides the imbalance that an organization view exists to show.
    /// </summary>
    public static readonly SampleCatalog.User[] Users =
    [
        new("Amara Okafor", "amara.okafor@northwind.example", Ordering),
        new("Jonas Lindqvist", "jonas.lindqvist@northwind.example", Ordering),

        new("Diego Fernandez", "diego.fernandez@northwind.example", Checkout),
        new("Mei Chen", "mei.chen@northwind.example", Checkout),

        new("Aisha Bello", "aisha.bello@northwind.example", Runtime)
    ];

    /// <summary>
    /// The manifest digests that the blueprint versions' tags resolve to in the sample's registry. The seeded artifact
    /// sources pin them.
    /// </summary>
    /// <remarks>
    /// Each was read from <c>ghcr.io</c> after its push, and <c>ArtifactFetcherTests</c> checks every one. When a
    /// version is pushed again, it reports DigestMismatch until its digest here is updated, which is correct.
    /// </remarks>
    private const string WebServiceDigest = "sha256:e15a11867df940d997dd0dfc56b10a0c2e8fa306add5295ae25ff6db310c854c";

    /// <summary>
    /// <c>web-service</c> 2.6.0, the first version that took a component's dependencies. It is deprecated since 2.9.0
    /// took the slot as <c>lembos.slot</c>.
    /// </summary>
    private const string WebServiceDependenciesDigest = "sha256:b4bb5e6aba2cd65122b32b490eca20c5f190a57d7f3176fb256c80c5022d4eeb";

    /// <summary>
    /// <c>web-service</c> 2.4.0, the version before the chart took a component's dependencies. It is deprecated and
    /// still resolves for anything pinned to it.
    /// </summary>
    private const string WebServicePreviousDigest = "sha256:50e7fd1a7617202f029c544e2023cbba242497df0f03cba9c98d3aa2523e4e30";

    /// <summary><c>web-service</c> 2.2.0, the oldest deprecated version.</summary>
    private const string WebServiceOldestDigest = "sha256:9356ba44441127d0507ec2b164746afa250d5fe519fe56f5054fe709c2a13337";

    /// <summary><c>web-service</c> 2.5.0-rc.1, the staged version a check finds before it is published.</summary>
    private const string WebServiceCandidateDigest = "sha256:b8ae14ec02d80db389d40ab5702853d5887210b91a43c11a9fbe26745c7ebdb3";

    private const string WorkerDigest = "sha256:0b981d0b06a5a957bf390a7a58b293a7636b98290d9353f533ce3db00399e217";

    /// <summary><c>worker</c> 1.10.0, the first version that took a component's dependencies.</summary>
    private const string WorkerDependenciesDigest = "sha256:d1104e8a8bbcc9dfe371b1350de68ba4bbd30762df6adc362205c6e126b600c1";

    /// <summary><c>worker</c> 1.9.0, before the chart took a component's dependencies.</summary>
    private const string WorkerPreviousDigest = "sha256:e63b0fcc4cada4c9b3e7b1b64acd23b65055278f683c43d6b5b70b70f17f156b";

    /// <summary>
    /// <c>postgres-cluster</c> 3.5.0 and <c>redis-cache</c> 2.1.0. They take the slot as <c>slot</c> and name each
    /// resource per placement (the environment, the slot and the resource), so the slots of one environment, which
    /// share an account and region, do not collide. The database takes a final snapshot only when its retention asks
    /// for one. The cache connects to whichever endpoint its replication group reports. On Floci that is only the
    /// configuration endpoint.
    /// </summary>
    private const string PostgresDigest = "sha256:4f3b2ced26f76cb2fcbd7e47278349b0af61cc391aa8bd5f1a3a0d2086b06312";

    private const string RedisDigest = "sha256:abb9533df625394e634a8bb8f4e3109d32004385c023e439ff30007ff1d7b5b3";

    /// <summary>
    /// <c>kubernetes-namespace</c> 1.4.0, the slot level's module. Its <c>stage</c> values are
    /// <c>EnvironmentStage</c>'s own <c>dev</c>/<c>test</c>/<c>staging</c>/<c>prod</c>, and it labels each namespace
    /// with its slot.
    /// </summary>
    private const string SubstrateDigest = "sha256:ca6698767056831f0ffa10c799368a511841456a470f7e9c5b3e03a27ba9fbb7";

    /// <summary>
    /// <c>aws-landing-zone</c> 3.1.0, which builds once per environment. It reads no slot, names the cluster after the
    /// environment, and publishes the region it was built in for each slot's target (ADR005). It reads the region and
    /// its zones from the provider.
    /// </summary>
    private const string LandingZoneDigest = "sha256:581fb0f3ca66faaa819f32dbb48adc814fd942a00300ceb69a84a7f7d1219a27";

    /// <summary>The blueprints every component, resource and environment in the sample is built from.</summary>
    /// <remarks>
    /// The platform squad owns them, not the teams that use them: a product team names <c>helm-web-service</c> and
    /// never sees the chart. Both tools and every blueprint type appear, because each is read differently. What each
    /// takes and returns is in <see cref="BlueprintContracts"/>.
    /// </remarks>
    public static readonly SampleCatalog.Blueprint[] Blueprints =
    [
        // The one blueprint carrying a history rather than a single version, because the golden path is the
        // one that would actually have one — and because a catalogue where every version is Published shows
        // none of what the version table is for. Its rows are the four states a version can be in, and
        // the two axes crossing: 2.2.0 is permitted and fetchable, 2.3.0 is neither, 2.5.0-rc.1 is not yet
        // either.
        new("platform/helm-web-service", BlueprintType.Component, BlueprintToolType.Helm,
            "3.16.2", "2.9.0", WebServiceDigest, Runtime,
            "The golden path for an HTTP service: deployment, service, ingress, autoscaler.",
            Superseded:
            [
                new SampleCatalog.SupersededVersion("2.2.0", VersionStatus.Deprecated,
                    "Superseded by 2.4.0. Nothing is wrong with it — anything still pinned to it keeps resolving.",
                    Digest: WebServiceOldestDigest),
                // Withdrawn *and* gone, which is one event rather than two: the tag was deleted because the
                // chart was bad, so the governance decision and the fetch failure have the same cause.
                new SampleCatalog.SupersededVersion("2.3.0", VersionStatus.Withdrawn,
                    "Shipped a readiness probe pointed at the liveness path, so a slow start read as a crash loop. The tag was pulled.",
                    Available: false),
                new SampleCatalog.SupersededVersion("2.4.0", VersionStatus.Deprecated,
                    "Superseded by 2.6.0, which takes a component's dependencies — its resources and the services it calls.",
                    Digest: WebServicePreviousDigest),
                new SampleCatalog.SupersededVersion("2.6.0", VersionStatus.Deprecated,
                    "Superseded by 2.9.0, which takes the slot as lembos.slot and no spec version, so a spec version that changes nothing restarts no pod.",
                    Digest: WebServiceDependenciesDigest)
            ],
            StagedVersion: "2.5.0-rc.1",
            StagedDigest: WebServiceCandidateDigest),
        new("platform/helm-worker", BlueprintType.Component, BlueprintToolType.Helm,
            "3.16.2", "1.11.0", WorkerDigest, Runtime,
            "A queue or stream consumer with no ingress and a scale-to-zero floor.",
            Superseded:
            [
                new SampleCatalog.SupersededVersion("1.9.0", VersionStatus.Deprecated,
                    "Superseded by 1.10.0, which takes a component's dependencies — its resources and the services it calls.",
                    Digest: WorkerPreviousDigest),
                new SampleCatalog.SupersededVersion("1.10.0", VersionStatus.Deprecated,
                    "Superseded by 1.11.0, which takes the slot as lembos.slot and no spec version, so a spec version that changes nothing restarts no pod.",
                    Digest: WorkerDependenciesDigest)
            ]),

        new("platform/postgres-cluster", BlueprintType.Resource, BlueprintToolType.Terraform,
            "1.9.5", "3.5.0", PostgresDigest, Runtime,
            "A managed Postgres cluster with backups, PITR, and a read replica.",
            DriftIgnores: [new ResourceDriftIgnore("aws_db_instance", null, ["domain_dns_ips", "enabled_cloudwatch_logs_exports"])]),
        // Keeps its state in its account's bucket rather than with the platform, so the S3 path stays walked. Its
        // replication group is written with no user groups and read back with an empty list of them, so every drift
        // check found that change, which no one made: the version leaves it out, as a blueprint author would.
        // Applied with OpenTofu, so the sample walks the second module tool as well: the module is the same either way.
        new("platform/redis-cache", BlueprintType.Resource, BlueprintToolType.OpenTofu,
            "1.13.9", "2.1.0", RedisDigest, Runtime,
            "A managed Redis instance, sized from a t-shirt class.",
            StateInBucket: true,
            DriftIgnores: [new ResourceDriftIgnore("aws_elasticache_replication_group", null, ["user_group_ids"])]),

        // The environment blueprint every environment in the sample is built from (ADR005). Its own module
        // is the foundation — network, identity, ingress and the cluster, built once per environment and
        // shared by every slot. Each slot builds a namespace on that cluster as its slot level, from the namespace
        // module carried in this version, so the two levels are pinned and changed together.
        //
        // And it says how to reach what it built: one Kubernetes target per slot, reached through the account
        // the landing zone was provisioned into by exchanging that account's AWS session for a cluster token.
        new("platform/aws-landing-zone", BlueprintType.Environment, BlueprintToolType.Terraform,
            "1.9.5", "3.1.0", LandingZoneDigest, Runtime,
            "An environment on AWS: VPC, subnets, IAM, EKS, load balancer and DNS, with a namespace per slot.",
            SlotLevel: new SampleCatalog.SlotModule(SlotSubstrate, "1.4.0", SubstrateDigest),
            Generates:
            [
                new SampleCatalog.Generation(
                    EnvironmentLevel.Slot,
                    ExecutionTargetType.KubernetesCluster,
                    CredentialMethod.EksIamTokenExchange,
                    [
                        (ConnectionFields.ServerUrl, "environment.outputs.cluster_endpoint"),
                        (ConnectionFields.CertificateAuthority, "environment.outputs.cluster_ca"),
                        (ConnectionFields.ClusterName, "environment.outputs.cluster_name"),
                        (ConnectionFields.Region, "environment.outputs.region"),
                        (ConnectionFields.Namespace, "outputs.namespace")
                    ])
            ])
    ];

    /// <summary>
    /// What both accounts are reached as: the role the app host makes in the emulator, assumed from the Orchestrator's
    /// own key there. With no role given, it is the emulator's deployer key itself, <c>floci</c> twice.
    /// </summary>
    /// <remarks>
    /// Owned by the group that owns the accounts, the narrowest owner a credential they name may have (ADR011). Nothing
    /// secret is seeded: the role holds no secret, and the deployer key's secret is public. Only the role reaches a
    /// cluster, because Floci 2.x refuses a cluster token signed with the public deployer key.
    /// </remarks>
    public const string EmulatorCredential = "platform/floci";

    public const string EmulatorCredentialOwner = Runtime;

    /// <summary>
    /// The local Azure emulator's development app, signed in as a service principal. Its tenant, app and secret are the
    /// emulator's own, which it accepts from anybody, so the secret is not secret.
    /// </summary>
    public const string AzureEmulatorCredential = "platform/floci-az";

    public const string AzureEmulatorTenant = "00000000-0000-0000-0000-000000000002";
    public const string AzureEmulatorApp = "11111111-1111-1111-1111-111111111111";
    public const string AzureEmulatorSecret = "floci-az-dev-secret";

    /// <summary>The emulator's default subscription, which a non-production module could be built in.</summary>
    public static readonly SampleCatalog.ExecutionTarget AzureSandbox =
        new("platform/azure-sandbox", ExecutionTargetType.AzureSubscription, Runtime, [],
            "A subscription in the local Azure emulator, for Azure modules tried without an Azure bill.",
            AccountId: "00000000-0000-0000-0000-000000000001");

    /// <summary>
    /// The local GCP emulator's service account, reached with a key. The emulator issues a token for any account and
    /// checks no signature, so the key is made when the sample is seeded and is not secret.
    /// </summary>
    public const string GcpEmulatorCredential = "platform/floci-gcp";

    public const string GcpEmulatorServiceAccount = "lembos@floci-local.iam.gserviceaccount.com";

    /// <summary>Where the project keeps its levels' state, in a bucket the platform names and makes.</summary>
    public const string GcpStateLocation = "EU";

    /// <summary>The emulator's default project, which a non-production module could be built in.</summary>
    public static readonly SampleCatalog.ExecutionTarget GcpSandbox =
        new("platform/gcp-sandbox", ExecutionTargetType.GcpProject, Runtime, [],
            "A project in the local GCP emulator, for Google modules tried without a Google bill.",
            AccountId: "floci-local");

    /// <summary>
    /// Two connected AWS accounts, because production and non-production are different accounts. An environment's
    /// region and slots live inside an account. They are not targets of their own.
    /// </summary>
    /// <remarks>
    /// Both point at the local emulator, so a fresh installation can provision without an AWS bill. Only the production
    /// account declares capabilities, which a placement rule scoped to production matches on.
    /// </remarks>
    public static readonly SampleCatalog.ExecutionTarget[] ExecutionTargets =
    [
        new("platform/aws-production", ExecutionTargetType.AwsAccount, Runtime,
            ["hardened-runtime", "backup-enabled", "pci-dss"],
            "The production account. Carries card traffic, so it is the only one attested for PCI.",
            AccountId: "000000000001"),
        new("platform/aws-nonproduction", ExecutionTargetType.AwsAccount, Runtime,
            [],
            "Shared non-production account. The sandbox lands here.",
            AccountId: "000000000002")
    ];

    /// <summary>Two business areas and the capabilities inside them.</summary>
    /// <remarks>
    /// A capability is a leaf, so this nesting is the deepest the model allows. The seeder passes a parent's type to
    /// each child, which proves that the aggregate enforces the rule.
    /// </remarks>
    public static readonly SampleCatalog.BusinessDomain[] BusinessDomains =
    [
        new($"{Company}/commerce", BusinessDomainType.BusinessArea, null, Commerce,
            "Choosing, pricing, and buying. Everything a customer does before fulfilment starts."),
        new($"{Company}/platform", BusinessDomainType.BusinessArea, null, Platform,
            "The internal capabilities the product areas are built on."),

        new("commerce/ordering", BusinessDomainType.Capability, $"{Company}/commerce", Ordering,
            "The order lifecycle: placement, amendment, cancellation, hand-off."),
        new("commerce/checkout", BusinessDomainType.Capability, $"{Company}/commerce", Checkout,
            "The funnel from basket to payment."),

        new("platform/runtime", BusinessDomainType.Capability, $"{Company}/platform", Runtime,
            "Clusters, environments, and the blueprints that fill them.")
    ];

    public static readonly SampleCatalog.SoftwareSystem[] SoftwareSystems =
    [
        new("ordering/order-management", "commerce/ordering", Ordering,
            "The order record and everything that changes it.", ["tier-1", "revenue-critical"]),
        new("checkout/checkout-experience", "commerce/checkout", Checkout,
            "The basket, the funnel, and the front end a customer actually sees.", ["tier-1", "customer-facing"]),
        new("platform/observability", "platform/runtime", Runtime,
            "Metric and log collection across every cluster.", ["internal"])
    ];

    /// <summary>
    /// Three interfaces: a request/response contract with a superseded version, an event stream, and a
    /// backend-for-frontend nothing else should call.
    /// </summary>
    public static readonly SampleCatalog.Api[] Apis =
    [
        new("ordering/orders-api", ApiType.OpenApi, LifecycleStage.Production,
            "ordering/order-management", Ordering, ["3.1.0", "3.2.0"],
            "Place, amend, and cancel orders. The most-consumed interface at Northwind.", ["tier-1"]),
        new("ordering/order-events", ApiType.AsyncApi, LifecycleStage.Production,
            "ordering/order-management", Ordering, ["2.0.0"],
            "The order lifecycle as a stream. Anything that reacts to orders reads this rather than polling.", ["events"]),
        new("checkout/checkout-api", ApiType.OpenApi, LifecycleStage.Beta,
            "checkout/checkout-experience", Checkout, ["1.8.0"],
            "The backend-for-frontend the checkout funnel calls. Not for other services.", ["bff"])
    ];

    /// <summary>
    /// Two provisioned dependencies, one per resource blueprint. Each has a spec that places it where the components
    /// that read it run.
    /// </summary>
    public static readonly SampleCatalog.Resource[] Resources =
    [
        new("ordering/orders-db", "platform/postgres-cluster", "ordering/order-management", Ordering,
            "The order ledger. Point-in-time recovery is mandatory here.", ["tier-1"], []),
        new("checkout/checkout-session-cache", "platform/redis-cache", "checkout/checkout-experience", Checkout,
            "In-flight baskets and funnel state. Loss is survivable; latency is not.", [], [])
    ];

    /// <summary>Five deployable units.</summary>
    /// <remarks>
    /// The dependency edges are the point: two other systems read the order stream. Each edge is wired through the
    /// component's spec, so a person can release the sandbox chain and see it work on the backend's
    /// <c>/dependencies</c>.
    /// </remarks>
    public static readonly SampleCatalog.Component[] Components =
    [
        // ── ordering/order-management ──
        new("ordering/order-api", "platform/helm-web-service", LifecycleStage.Production,
            "ordering/order-management", null, Ordering,
            "The order service. Everything that creates or changes an order goes through it.",
            ["tier-1", "java"],
            Provides: ["ordering/orders-api"],
            Consumes: [],
            DependsOn: ["ordering/orders-db"]),
        new("ordering/order-event-publisher", "platform/helm-worker", LifecycleStage.Production,
            "ordering/order-management", null, Ordering,
            "Publishes the order lifecycle from the transactional outbox.",
            ["events", "java"],
            Provides: ["ordering/order-events"],
            Consumes: [],
            DependsOn: ["ordering/orders-db"]),

        // ── checkout/checkout-experience ──
        new("checkout/checkout-bff", "platform/helm-web-service", LifecycleStage.Production,
            "checkout/checkout-experience", null, Checkout,
            "The funnel's backend-for-frontend. Places orders through the order service, and follows them on the stream.",
            ["bff", "typescript"],
            Provides: ["checkout/checkout-api"],
            Consumes: ["ordering/orders-api", "ordering/order-events"],
            // The order service it calls as well as the API it consumes: the API is the contract, the component is
            // what is reached — its host, read where the backend runs.
            DependsOn: ["checkout/checkout-session-cache", "ordering/order-api"]),
        new("checkout/cart-service", "platform/helm-web-service", LifecycleStage.Production,
            "checkout/checkout-experience", null, Checkout,
            "Holds baskets between visits.",
            ["typescript"], [], ["ordering/orders-api"], ["checkout/checkout-session-cache"]),

        // ── platform/observability ──
        new("platform/order-flow-monitor", "platform/helm-worker", LifecycleStage.Experimental,
            "platform/observability", null, Runtime,
            "Watches the order stream for stalls. Experimental, and has written no spec yet.",
            ["internal"], [], ["ordering/order-events"], [])
    ];

    /// <summary>The module each slot builds on top of its environment's landing zone.</summary>
    public const string SlotSubstrate = "kubernetes-namespace";

    /// <summary>The landing zone every environment in the sample sits on.</summary>
    public const string LandingZone = "platform/aws-landing-zone";

    /// <summary>The zone an environment publishes under, which its foundation echoes back as an output.</summary>
    private static string Domain(string name) => $"{name}.northwind.example.com";

    /// <summary>What an environment supplies to its foundation, the landing zone.</summary>
    /// <remarks>
    /// Declared on the version, never per slot. Slots that resolve to one placement share a landing zone, so a slot
    /// value would let two of them disagree about one VPC. A slot gives its foundation only its dimensions.
    /// </remarks>
    private static (string Name, string Json)[] Landing(string name, string cidr, int availabilityZones) =>
        [
            ("cidr_block", $"\"{cidr}\""),
            ("availability_zones", availabilityZones.ToString()),
            ("kubernetes_version", "\"1.31\""),
            ("ingress_domain", $"\"{Domain(name)}\""),
            ("tags", $$"""{"environment":"{{name}}","managed-by":"lembos"}""")
        ];

    /// <summary>One slot: what distinguishes it, and what it supplies to the slot level it builds.</summary>
    /// <remarks>
    /// The quota is the only value per slot: a slot knows how much of a shared cluster it may use. Each quota leaves
    /// room for one pod more than is placed there. A rolling update starts a new pod before it stops an old one, and a
    /// full slot refuses that pod, so the release waits until its timeout.
    /// </remarks>
    private static SampleCatalog.Slot Slot(string name, string[] dimensions, string cpu, int pods) =>
        new(name, dimensions,
            [
                ("quota", $$"""
                    {"requests_cpu":"{{cpu}}","requests_memory":"{{pods * 2}}Gi","limits_cpu":"{{cpu}}","limits_memory":"{{pods * 4}}Gi","pods":{{pods}}}
                    """),
                // Empty is the default a network policy should have: a namespace reaches itself and nothing
                // else until somebody writes down what else it needs.
                ("allowed_namespaces", "[]")
            ]);

    /// <summary>
    /// The authored half of <c>environment.outputs.*</c>: exactly the names that the sample's component and resource
    /// blueprints read and that no provision produces.
    /// </summary>
    /// <remarks>
    /// The landing zone's provision produces the other half. Every environment is size class <c>small</c>, because the
    /// sample's clusters are one emulated node each and a larger class would leave pods unscheduled.
    /// </remarks>
    private static (string Name, string Json)[] Outputs() =>
        [
            ("tier", "\"small\""),
            // The class the landing zone's AWS Load Balancer Controller answers to. Authored rather than
            // produced: it is a convention the platform team chose, not something Terraform discovers.
            ("ingressClass", "\"alb\"")
        ];

    /// <summary>Two environments, each on the landing zone. Production is divided by market into slots.</summary>
    /// <remarks>
    /// Every slot has a country, the sandbox's too, because the landing zone requires one of every slot.
    /// </remarks>
    public static readonly SampleCatalog.Environment[] Environments =
    [
        new($"{Company}/sandbox", EnvironmentType.Shared, EnvironmentStage.Development, Runtime,
            "Where anything may be tried, and anything may be broken.",
            [Slot("default", ["country=nl"], "6", 40)],
            LandingZone, Landing("sandbox", "10.10.0.0/16", 2),
            Outputs(), HomeRegion),
        new($"{Company}/prod", EnvironmentType.Shared, EnvironmentStage.Production, Runtime,
            "Live. Subdivided by market, so a rollout can take one slot at a time.",
            [
                Slot("eu-west", ["country=nl"], "16", 160),
                Slot("eu-north", ["country=se"], "16", 160)
            ],
            LandingZone, Landing("prod", "10.40.0.0/16", 3),
            Outputs(), HomeRegion)
    ];

    /// <summary>
    /// Where both environments are built: the region their account's entry pins. Every provider block in the
    /// environment uses it, and the landing zone reads its region and zones from it.
    /// </summary>
    public const string HomeRegion = "eu-west-1";
}
