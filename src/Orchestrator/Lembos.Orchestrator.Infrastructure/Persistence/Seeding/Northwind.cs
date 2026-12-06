using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>Northwind Retail Group: an invented retailer, catalogued the way a real one would be.</summary>
/// <remarks>
/// Small, so a fresh installation plans two environments, not a fleet. Imperfect on purpose, because the Portal shows
/// each of these states: one component is experimental and has no spec, one blueprint has deprecated, withdrawn and
/// staged versions, and one API has a superseded contract.
/// </remarks>
public static class Northwind
{
    /// <summary>The namespace the company's own top-level entities live in.</summary>
    public const string Company = "northwind";

    /// <summary>The domain of the sample's addresses, unless an installation names one that receives mail.</summary>
    /// <remarks>RFC 2606 reserves it, so an invitation sent to it can never reach a real person.</remarks>
    public const string MailDomain = "northwind.example";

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
    /// <remarks>
    /// Four are Contributors. Aisha Bello, who runs the platform, is a Maintainer in the root group as well as her
    /// squad, so she approves and promotes the others' work in every team. Without her, only the bootstrap
    /// administrator could, and the people trying the sample would share its account.
    /// </remarks>
    public static readonly SampleCatalog.User[] Users =
    [
        new("Amara Okafor", "amara.okafor", Ordering),
        new("Jonas Lindqvist", "jonas.lindqvist", Ordering),

        new("Diego Fernandez", "diego.fernandez", Checkout),
        new("Mei Chen", "mei.chen", Checkout),

        new("Aisha Bello", "aisha.bello", Runtime, BuiltInRoles.MaintainerName, AlsoIn: RootGroup)
    ];

    /// <summary>
    /// The manifest digests that the blueprint versions' tags resolve to in the sample's registry. The seeded artifact
    /// sources pin them.
    /// </summary>
    /// <remarks>
    /// Each was read from <c>ghcr.io</c> after its push, and <c>ArtifactFetcherTests</c> checks every one. When a
    /// version is pushed again, it reports DigestMismatch until its digest here is updated, which is correct. Every
    /// package starts at 1.0.0 with the sample repository's first public commit. The charts read a binding's URL from
    /// the slot's vault where the slot keeps one, join a binding's endpoint to its port, and declare every value in their
    /// schema, which is what a blueprint version imports.
    /// </remarks>
    private const string ServiceDigest = "sha256:ffdd7c43750b88467d4b47559e1466214f6dba7c1bec210a2b14de03823631f6";

    private const string WorkerDigest = "sha256:cb103fa812b1fb1d4717b06054bee736f45a084f14f3a12e362cca051fe8ed90";

    /// <summary>
    /// <c>aws/postgres</c> and <c>aws/redis</c>. They take the slot as <c>slot</c> and name each resource per placement
    /// (the environment, the slot and the resource), so the slots of one environment, which share an account and region,
    /// do not collide. The database takes a final snapshot only when its retention asks for one.
    /// </summary>
    private const string PostgresDigest = "sha256:0671a7682ce15a2eb2bb06b03746546ffa848907c20df426912825b78a9a129a";

    private const string RedisDigest = "sha256:98cc6fbc3495d8014c5519b07ca6539b8dc8632594e453f913729c71c1a2b5d8";

    /// <summary>
    /// <c>aws/namespace</c>, the slot level's module. Its <c>stage</c> values are <c>EnvironmentStage</c>'s own
    /// <c>dev</c>/<c>test</c>/<c>staging</c>/<c>prod</c>, and it labels each namespace with its slot.
    /// </summary>
    private const string SubstrateDigest = "sha256:86dadf20abc675579e98a63ea2467035e441f0281b43fc7500f2d822287d5877";

    /// <summary>
    /// <c>aws/landing-zone</c>, which builds once per environment. It reads no slot, names the cluster after the
    /// environment, and publishes the region it was built in for each slot's target (ADR005). It reads the region and
    /// its zones from the provider.
    /// </summary>
    private const string LandingZoneDigest = "sha256:ba1eff44347c3b76d66679b6666b3e12a6ef3b59439f32a3954967199059e721";

    // ── Azure ──

    /// <summary>
    /// <c>azure/landing-zone</c>: the Azure twin of the AWS landing zone, which keeps no kubeconfig. The platform
    /// reaches its cluster through the subscription's identity (ADR011).
    /// </summary>
    /// <remarks>
    /// The Azure modules name their tags without a slash, which Azure refuses in a tag's name and the emulator accepted.
    /// It takes node_vm_size, for a region or subscription that does not offer the stage's size, and node_count, since
    /// one 2-vCPU node cannot hold a component beside AKS's own pods; dev and test get two nodes of their own. It and the
    /// namespace, postgres and redis modules take the instance's marks as instance_marks and tag everything with them,
    /// since azurerm has no tags for every resource.
    /// </remarks>
    private const string AzureLandingZoneDigest = "sha256:a8c00c0a9dedfd9898f2d88b4a23801867bcb22ea68653e43b3aeb45f7e0a1c9";

    /// <summary>
    /// <c>azure/namespace</c>, the Azure landing zone's slot level, which tags the slot's identity as the resources
    /// are tagged.
    /// </summary>
    private const string AzureSubstrateDigest = "sha256:b14406454ca6af4ad3a6faca200e6619f8bc35682fd78133ef6324e468f87d46";

    /// <summary>
    /// <c>azure/postgres</c> and <c>azure/redis</c>, on the same five inputs as the AWS modules and the instance's
    /// marks. Each finds its environment's resource group, vault and outbound address by name.
    /// </summary>
    private const string AzurePostgresDigest = "sha256:b7d06b2fae75ab4a8ea1f6cef97cd761416f6e4b22279cfbc8e72e8047fe662e";

    /// <summary>
    /// <c>azure/redis</c>: an Azure Managed Redis, since Azure no longer creates an Azure Cache for Redis.
    /// </summary>
    private const string AzureRedisDigest = "sha256:f4a6de456907faf9277e4b33d6a58e2359c14a59a7a15e7f9f825ed05801d5eb";

    /// <summary>The blueprints every component, resource and environment in the sample is built from.</summary>
    /// <remarks>
    /// The platform squad owns them, not the teams that use them: a product team names <c>kubernetes/service</c> and
    /// never sees the chart. Each is in a namespace for where it runs, as its package is in a folder for it: a chart runs
    /// on any cluster, a module in its own cloud. Both tools and every blueprint type appear, because each is read
    /// differently. What each takes and returns is in <see cref="BlueprintContracts"/>.
    /// </remarks>
    public static readonly SampleCatalog.Blueprint[] Blueprints =
    [
        new("kubernetes/service", BlueprintType.Component, BlueprintToolType.Helm,
            "3.16.2", "1.0.0", ServiceDigest, Runtime,
            "The golden path for an HTTP service: deployment, service, ingress, autoscaler.",
            RunsOn: [LandingZone, AzureLandingZone]),
        new("kubernetes/worker", BlueprintType.Component, BlueprintToolType.Helm,
            "3.16.2", "1.0.0", WorkerDigest, Runtime,
            "A queue or stream consumer with no ingress and a scale-to-zero floor.",
            RunsOn: [LandingZone, AzureLandingZone]),

        new(AwsPostgres, BlueprintType.Resource, BlueprintToolType.Terraform,
            "1.9.5", "1.0.0", PostgresDigest, Runtime,
            "A managed Postgres cluster with backups, PITR, and a read replica.",
            DriftIgnores: [new ResourceDriftIgnore("aws_db_instance", null, ["domain_dns_ips", "enabled_cloudwatch_logs_exports"])],
            RunsOn: [LandingZone]),
        // Keeps its state in its account's bucket rather than with the platform, so the S3 path stays walked. Its
        // replication group is written with no user groups and read back with an empty list of them, so every drift
        // check found that change, which no one made: the version leaves it out, as a blueprint author would.
        // Applied with OpenTofu, so the sample walks the second module tool as well: the module is the same either way.
        new(AwsRedis, BlueprintType.Resource, BlueprintToolType.OpenTofu,
            "1.13.9", "1.0.0", RedisDigest, Runtime,
            "A managed Redis instance, sized from a t-shirt class.",
            StateInBucket: true,
            DriftIgnores: [new ResourceDriftIgnore("aws_elasticache_replication_group", null, ["user_group_ids"])],
            RunsOn: [LandingZone]),

        new("azure/postgres", BlueprintType.Resource, BlueprintToolType.Terraform,
            "1.9.5", "1.0.0", AzurePostgresDigest, Runtime,
            "A PostgreSQL flexible server that admits only its environment's outbound address.",
            RunsOn: [AzureLandingZone]),
        new("azure/redis", BlueprintType.Resource, BlueprintToolType.OpenTofu,
            "1.13.9", "1.0.0", AzureRedisDigest, Runtime,
            "An Azure Managed Redis reached over TLS only.",
            RunsOn: [AzureLandingZone]),

        // The environment blueprint every environment in the sample is built from (ADR005). Its own module
        // is the foundation — network, identity, ingress and the cluster, built once per environment and
        // shared by every slot. Each slot builds a namespace on that cluster as its slot level, from the namespace
        // module carried in this version, so the two levels are pinned and changed together.
        //
        // And it says how to reach what it built: one Kubernetes target per slot, reached through the account
        // the landing zone was provisioned into by exchanging that account's AWS session for a cluster token.
        new(LandingZone, BlueprintType.Environment, BlueprintToolType.Terraform,
            "1.9.5", "1.1.1", LandingZoneDigest, Runtime,
            "An environment on AWS: VPC, subnets, IAM, EKS, load balancer and DNS, with a namespace per slot.",
            SlotLevel: new SampleCatalog.SlotModule(SlotSubstrate, "1.0.0", SubstrateDigest),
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
            ]),

        // The same shape on Azure: the subscription's identity reaches each slot's namespace. A real cluster signs it in
        // with Entra; the emulator's cluster has no Entra sign-in, so there the platform asks for the cluster's admin
        // credential instead (EmulatorMethod).
        new(AzureLandingZone, BlueprintType.Environment, BlueprintToolType.Terraform,
            "1.9.5", "1.0.0", AzureLandingZoneDigest, Runtime,
            "An environment on Azure: a network, AKS, a Key Vault and one outbound address, with a namespace per slot.",
            SlotLevel: new SampleCatalog.SlotModule(AzureSlotSubstrate, "1.0.0", AzureSubstrateDigest),
            Generates:
            [
                new SampleCatalog.Generation(
                    EnvironmentLevel.Slot,
                    ExecutionTargetType.KubernetesCluster,
                    CredentialMethod.AksEntraTokenExchange,
                    [
                        (ConnectionFields.ServerUrl, "environment.outputs.cluster_endpoint"),
                        (ConnectionFields.CertificateAuthority, "environment.outputs.cluster_ca"),
                        (ConnectionFields.ClusterName, "environment.outputs.cluster_name"),
                        (ConnectionFields.ResourceGroup, "environment.outputs.resource_group"),
                        (ConnectionFields.Namespace, "outputs.namespace")
                    ],
                    EmulatorMethod: CredentialMethod.AksAdminCredentialExchange)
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

    /// <summary>What a real account is reached as, when a role is configured (<see cref="SampleDataConfig.AwsRoleArn"/>).</summary>
    public const string AwsRoleCredential = "platform/aws-role";

    /// <summary>What a real account is reached as otherwise: the identity the platform's pods run with.</summary>
    public const string AwsAmbientCredential = "platform/aws-workload-identity";

    /// <summary>
    /// The local Azure emulator's development app, signed in as a service principal. Its tenant, app and secret are the
    /// emulator's own, which it accepts from anybody, so the secret is not secret.
    /// </summary>
    public const string AzureEmulatorCredential = "platform/floci-az";

    public const string AzureEmulatorTenant = "00000000-0000-0000-0000-000000000002";
    public const string AzureEmulatorApp = "11111111-1111-1111-1111-111111111111";
    public const string AzureEmulatorSecret = "floci-az-dev-secret";

    /// <summary>The emulator's default subscription, which both Azure targets name unless a real one is configured.</summary>
    public const string AzureEmulatorSubscription = "00000000-0000-0000-0000-000000000001";

    /// <summary>
    /// The AWS accounts' Azure twins: production and non-production, as two targets. They name one subscription, the
    /// emulator's or the one configured (<see cref="SampleDataConfig.AzureSubscriptionId"/>), because a sample asks
    /// nobody for a second one. Only the production target declares capabilities, as on AWS.
    /// </summary>
    public static readonly SampleCatalog.ExecutionTarget[] AzureSubscriptions =
    [
        new("platform/azure-production", ExecutionTargetType.AzureSubscription, Runtime,
            ["hardened-runtime", "backup-enabled", "pci-dss"],
            "The production subscription. Carries card traffic, so it is the only one attested for PCI.",
            AccountId: AzureEmulatorSubscription),
        new("platform/azure-nonproduction", ExecutionTargetType.AzureSubscription, Runtime,
            [],
            "The non-production subscription. The sandbox lands here.",
            AccountId: AzureEmulatorSubscription)
    ];

    /// <summary>What a real subscription is reached as: the managed identity the platform runs with.</summary>
    public const string AzureAmbientCredential = "platform/azure-workload-identity";

    /// <summary>
    /// Two connected AWS accounts, because production and non-production are different accounts. An environment's
    /// region and slots live inside an account. They are not targets of their own.
    /// </summary>
    /// <remarks>
    /// Both point at the local emulator, so a fresh installation can provision without an AWS bill, or both name the real
    /// account configured (<see cref="SampleDataConfig.AwsAccountId"/>), because a sample asks nobody for a second one.
    /// Only the production account declares capabilities, which a placement rule scoped to production matches on.
    /// </remarks>
    public static readonly SampleCatalog.ExecutionTarget[] AwsAccounts =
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
    /// Two provisioned dependencies, built from the cloud's own modules. Each has a spec that places it where the
    /// components that read it run.
    /// </summary>
    public static SampleCatalog.Resource[] ResourcesOn(string cloud) =>
    [
        new("ordering/orders-db", $"{cloud}/postgres", "ordering/order-management", Ordering,
            "The order ledger. Point-in-time recovery is mandatory here.", ["tier-1"], []),
        new("checkout/checkout-session-cache", $"{cloud}/redis", "checkout/checkout-experience", Checkout,
            "In-flight baskets and funnel state. Loss is survivable; latency is not.", [], [])
    ];

    /// <summary>The clouds the sample may be built in: one at a time, with the same environments in each.</summary>
    public static readonly string[] Clouds = [SampleDataConfig.Aws, SampleDataConfig.Azure];

    /// <summary>Five deployable units.</summary>
    /// <remarks>
    /// The dependency edges are the point: two other systems read the order stream. Each edge is wired through the
    /// component's spec, so a person can release the sandbox chain and see it work on the backend's
    /// <c>/dependencies</c>.
    /// </remarks>
    public static readonly SampleCatalog.Component[] Components =
    [
        // ── ordering/order-management ──
        new("ordering/order-api", Service, LifecycleStage.Production,
            "ordering/order-management", null, Ordering,
            "The order service. Everything that creates or changes an order goes through it.",
            ["tier-1", "java"],
            Provides: ["ordering/orders-api"],
            Consumes: [],
            DependsOn: ["ordering/orders-db"]),
        new("ordering/order-event-publisher", Worker, LifecycleStage.Production,
            "ordering/order-management", null, Ordering,
            "Publishes the order lifecycle from the transactional outbox.",
            ["events", "java"],
            Provides: ["ordering/order-events"],
            Consumes: [],
            DependsOn: ["ordering/orders-db"]),

        // ── checkout/checkout-experience ──
        new("checkout/checkout-bff", Service, LifecycleStage.Production,
            "checkout/checkout-experience", null, Checkout,
            "The funnel's backend-for-frontend. Places orders through the order service, and follows them on the stream.",
            ["bff", "typescript"],
            Provides: ["checkout/checkout-api"],
            Consumes: ["ordering/orders-api", "ordering/order-events"],
            // The order service it calls as well as the API it consumes: the API is the contract, the component is
            // what is reached — its host, read where the backend runs.
            DependsOn: ["checkout/checkout-session-cache", "ordering/order-api"]),
        new("checkout/cart-service", Service, LifecycleStage.Production,
            "checkout/checkout-experience", null, Checkout,
            "Holds baskets between visits.",
            ["typescript"], [], ["ordering/orders-api"], ["checkout/checkout-session-cache"]),

        // ── platform/observability ──
        new("platform/order-flow-monitor", Worker, LifecycleStage.Experimental,
            "platform/observability", null, Runtime,
            "Watches the order stream for stalls. Experimental, and has written no spec yet.",
            ["internal"], [], ["ordering/order-events"], [])
    ];

    /// <summary>The module each slot builds on top of its environment's landing zone.</summary>
    public const string SlotSubstrate = "aws/namespace";

    public const string AzureSlotSubstrate = "azure/namespace";

    /// <summary>The landing zone the AWS environments sit on.</summary>
    public const string LandingZone = "aws/landing-zone";

    /// <summary>The landing zone the Azure environment sits on.</summary>
    public const string AzureLandingZone = "azure/landing-zone";

    /// <summary>The component blueprints, which run on either landing zone's cluster.</summary>
    public const string Service = "kubernetes/service";

    public const string Worker = "kubernetes/worker";

    private const string AwsPostgres = "aws/postgres";
    private const string AwsRedis = "aws/redis";

    /// <summary>The domain the environments publish under unless the installation names one.</summary>
    public const string IngressDomain = "example.com";

    /// <summary>The zone an environment publishes under, which its foundation echoes back as an output.</summary>
    private static string Domain(string name, string ingressDomain) => $"{name}.northwind.{ingressDomain}";

    /// <summary>What an environment supplies to its foundation, the landing zone.</summary>
    /// <remarks>
    /// Declared on the version, never per slot. Slots that resolve to one placement share a landing zone, so a slot
    /// value would let two of them disagree about one VPC. A slot gives its foundation only its dimensions.
    /// </remarks>
    /// <remarks>
    /// EKS Auto Mode gives each component's Ingress its load balancer, so the sample installs no controller in the
    /// cluster, in an emulator or a real account.
    /// </remarks>
    private static (string Name, string Json)[] Landing(string name, string cidr, int availabilityZones, string ingressDomain) =>
        [
            ("cidr_block", $"\"{cidr}\""),
            ("availability_zones", availabilityZones.ToString()),
            ("kubernetes_version", "\"1.31\""),
            ("ingress_domain", $"\"{Domain(name, ingressDomain)}\""),
            ("load_balancing", "\"auto_mode\""),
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
    /// <param name="ingressClass">
    /// The class the landing zone's ingress controller answers to: the AWS Load Balancer Controller's, or AKS web app
    /// routing's. Authored rather than produced: it is a convention the platform team chose, not something Terraform
    /// discovers.
    /// </param>
    /// <param name="ingressPort">The port its load balancers are reached on from outside; null for HTTP's own.</param>
    private static (string Name, string Json)[] Outputs(int? ingressPort, string ingressClass = "alb") =>
        [
            ("tier", "\"small\""),
            ("ingressClass", $"\"{ingressClass}\""),
            ("ingressPortSuffix", ingressPort is { } port and not 80 ? $"\":{port}\"" : "\"\"")
        ];

    /// <summary>What an Azure environment supplies to its landing zone.</summary>
    /// <remarks>
    /// The region is an input here, not the target's: an Azure subscription has no region, and the azurerm provider takes
    /// none. Workload identity and Entra sign-in are read from the target, which is off for the emulator.
    /// </remarks>
    private static (string Name, string Json)[] AzureLanding(
        string name, string cidr, AzurePlacement placement, string ingressDomain) =>
        [
            ("location", $"\"{placement.Location}\""),
            ("cidr_block", $"\"{cidr}\""),
            ("kubernetes_version", $"\"{placement.KubernetesVersion}\""),
            ("ingress_domain", $"\"{Domain(name, ingressDomain)}\""),
            ("tags", $$"""{"environment":"{{name}}","managed-by":"lembos"}"""),
            .. placement.NodeVmSize is { } size ? [("node_vm_size", $"\"{size}\"")] : Array.Empty<(string, string)>()
        ];

    /// <summary>
    /// Where the Azure environments are built, the Kubernetes version their clusters run, and, where the stage's size is
    /// not offered, their nodes' VM size.
    /// </summary>
    /// <remarks>
    /// The defaults suit the emulator, which takes any region, version and size. A real subscription names its own: a
    /// region that offers it room, and a version AKS still offers there, which changes every few months. A trial
    /// subscription may also be refused the stage's size, as germanywestcentral refuses it the B-series.
    /// </remarks>
    public sealed record AzurePlacement(
        string Location = AzureRegion, string KubernetesVersion = AzureKubernetesVersion, string? NodeVmSize = null);

    public const string AzureRegion = "westeurope";
    public const string AzureKubernetesVersion = "1.31";

    /// <summary>
    /// Two environments, the same on every cloud: a sandbox, and production divided by market into slots.
    /// </summary>
    /// <remarks>
    /// Every slot has a country, the sandbox's too, because both landing zones require one of every slot. Only the
    /// landing zone, what it is given, and the targets differ from one cloud to the other.
    /// </remarks>
    /// <param name="ingressDomain">The domain the environments publish under (<see cref="SampleDataConfig.IngressDomain"/>).</param>
    /// <param name="ingressPort">The port they are reached on from outside (<see cref="SampleDataConfig.IngressPort"/>).</param>
    public static SampleCatalog.Environment[] EnvironmentsOn(
        string cloud, AzurePlacement? azure = null, string ingressDomain = IngressDomain, int? ingressPort = null)
    {
        var placement = azure ?? new AzurePlacement();
        var (landingZone, landing, outputs, region) = cloud == SampleDataConfig.Azure
            ? (AzureLandingZone,
                (Func<string, string, int, (string, string)[]>)((name, cidr, _) => AzureLanding(name, cidr, placement, ingressDomain)),
                Outputs(ingressPort, "webapprouting.kubernetes.azure.com"), (string?)null)
            : (LandingZone,
                (Func<string, string, int, (string, string)[]>)((name, cidr, zones) => Landing(name, cidr, zones, ingressDomain)),
                Outputs(ingressPort), HomeRegion);

        return
        [
            new($"{Company}/sandbox", EnvironmentType.Shared, EnvironmentStage.Development, Runtime,
                "Where anything may be tried, and anything may be broken.",
                [Slot("default", ["country=nl"], "6", 40)],
                landingZone, landing("sandbox", "10.10.0.0/16", 2),
                outputs, region, Target: $"platform/{cloud}-nonproduction"),
            new($"{Company}/prod", EnvironmentType.Shared, EnvironmentStage.Production, Runtime,
                "Live. Subdivided by market, so a rollout can take one slot at a time.",
                [
                    Slot("eu-west", ["country=nl"], "16", 160),
                    Slot("eu-north", ["country=se"], "16", 160)
                ],
                landingZone, landing("prod", "10.40.0.0/16", 3),
                outputs, region, Target: $"platform/{cloud}-production")
        ];
    }

    /// <summary>
    /// Where both environments are built: the region their account's entry pins. Every provider block in the
    /// environment uses it, and the landing zone reads its region and zones from it.
    /// </summary>
    public const string HomeRegion = "eu-west-1";
}
