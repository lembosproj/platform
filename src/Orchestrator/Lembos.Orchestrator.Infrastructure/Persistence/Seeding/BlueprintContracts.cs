using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>What each sample blueprint takes and what it returns, as the rows a version declares.</summary>
/// <remarks>
/// These are the real contracts in the <c>lembosproj/northwind</c> repository: every input is a key of the chart's
/// <c>values.yaml</c> or a <c>variable</c> of the module, and every output is one the module emits or the chart's
/// release names. They follow ADR014: what differs per environment is read from <c>environment.outputs.*</c>, and only
/// what is the application's own, such as replicas and ports, is left to the spec.
/// </remarks>
internal static class BlueprintContracts
{
    /// <summary>The inputs a blueprint's own module takes, or none.</summary>
    public static IReadOnlyList<InputDeclaration> InputsFor(string blueprintName) =>
        Inputs.GetValueOrDefault(blueprintName) ?? [];

    /// <summary>The outputs a blueprint's own module returns, or none.</summary>
    public static IReadOnlyList<OutputDeclaration> OutputsFor(string blueprintName) =>
        Outputs.GetValueOrDefault(blueprintName) ?? [];

    /// <summary>What an environment blueprint's slot level takes.</summary>
    public static IReadOnlyList<InputDeclaration> SlotInputsFor(string module) => SlotInputs.GetValueOrDefault(module) ?? [];

    /// <summary>What an environment blueprint's slot level returns.</summary>
    public static IReadOnlyList<OutputDeclaration> SlotOutputsFor(string module) => SlotOutputs.GetValueOrDefault(module) ?? [];

    /// <summary>The dimensions an environment blueprint requires of every slot, or none.</summary>
    public static IReadOnlyList<DimensionDefinition> DimensionsFor(string blueprintName) =>
        blueprintName is Northwind.LandingZone or Northwind.AzureLandingZone
            ?
            [
                // The market a slot serves — what a workload placed there reads to behave locally. Not where anything
                // is built: every slot shares the environment's one landing zone (ADR005).
                new DimensionDefinition("country", "The market the slot serves, read by what is deployed into it.")
            ]
            : [];

    // ── Shared shapes ──

    private const string Text = """{"type":"string"}""";

    /// <summary>A string an output may leave null, such as a replica's endpoint where there is no replica.</summary>
    private const string NullableText = """{"type":["string","null"]}""";

    private const string Labels = """{"type":"object","additionalProperties":{"type":"string"}}""";

    /// <summary>
    /// A size the chart or module turns into requests and limits itself. The environment publishes which size it runs
    /// at, and the enum closes the values, so a spec may change it without pinning one environment's answer.
    /// </summary>
    private const string SizeClass = """{"enum":["small","medium","large"]}""";

    private const string Stage = """{"enum":["dev","test","staging","prod"]}""";

    private static InputDeclaration Reads(string name, string reference, string? type = Text, bool required = false) =>
        new(name, type, required, Bindings: [InputBinding.Read(string.Empty, reference)]);

    private static InputDeclaration Spec(string name, string type, string? declaredDefault = null, string? description = null) =>
        new(name, type, Description: description, DeclaredDefault: declaredDefault,
            Bindings: Supplied(type, InputProvider.Spec));

    private static InputDeclaration Environment(
        string name, string type, string? declaredDefault = null, string? description = null) =>
        new(name, type, Description: description, DeclaredDefault: declaredDefault,
            Bindings: Supplied(type, InputProvider.Environment));

    /// <summary>
    /// The bindings of an input that a side supplies: one per member when the type names members, as the editor binds
    /// them, otherwise one for the whole value.
    /// </summary>
    private static IReadOnlyList<InputBinding> Supplied(string type, InputProvider provider) =>
        JsonNode.Parse(type)?["properties"] is JsonObject { Count: > 0 } members
            ? [.. members.Select(member => InputBinding.Supplied(member.Key, provider))]
            : [InputBinding.Supplied(string.Empty, provider)];

    /// <summary>Who this is, which every chart renders into its labels and its object names.</summary>
    /// <remarks>
    /// Only values that do not change from one deploy to the next. A chart renders these into every object's labels and
    /// its pods, so a value that changed would restart every pod at every spec version. The Orchestrator answers what
    /// was deployed, through the instance each object is marked with (ADR005).
    /// </remarks>
    private static InputDeclaration Identity() =>
        new("lembos",
            """{"type":"object","properties":{"component":{"type":"string"},"environment":{"type":"string"},"slot":{"type":"string"}}}""",
            Required: true,
            Description: "Who this is.",
            Bindings:
            [
                InputBinding.Read("component", "component.qualifiedName"),
                InputBinding.Read("environment", "environment.name"),
                InputBinding.Read("slot", "environment.slot.name")
            ]);

    /// <summary>
    /// The build the release names, which a spec cannot change, and how it is pulled, which the developer decides.
    /// </summary>
    private static InputDeclaration Image() =>
        new("image",
            """{"type":"object","properties":{"repository":{"type":"string"},"tag":{"type":"string"},"digest":{"type":"string"},"pullPolicy":{"enum":["Always","IfNotPresent","Never"]}}}""",
            Required: true,
            Bindings:
            [
                InputBinding.Read("repository", "artifact.repository"),
                InputBinding.Read("tag", "artifact.tag"),
                InputBinding.Read("digest", "artifact.digest"),
                InputBinding.Supplied("pullPolicy", InputProvider.Spec)
            ]);

    private const string Ports =
        """{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"port":{"type":"integer","minimum":1,"maximum":65535},"protocol":{"type":"string"},"isPublic":{"type":"boolean"}},"required":["name","port"]}}""";

    /// <summary>The chart's sizes, defaulting to the tier the environment publishes.</summary>
    private static InputDeclaration ChartSize() =>
        new("sizeClass", SizeClass, DeclaredDefault: "\"small\"",
            Description: "Drives requests and limits. Defaults to the tier the environment runs at.",
            Bindings: [InputBinding.Read(string.Empty, "environment.outputs.tier").WithProvider(InputProvider.Spec)]);

    /// <summary>
    /// The settings a chart projects as environment variables: the spec's, layered per environment and slot.
    /// </summary>
    private static InputDeclaration Config() =>
        new("config", Labels,
            Description: "Settings projected as environment variables.",
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Spec)]);

    /// <summary>
    /// The resources a component depends on, keyed by a handle: where each is, and where its credential lives, never
    /// the credential itself. The spec answers each from what the resource publishes where the component runs (ADR014).
    /// </summary>
    /// <remarks>
    /// A resource module publishes its endpoint and its port apart, and the chart joins them, so both are bound.
    /// </remarks>
    private static InputDeclaration ResourceBindings() =>
        new("resourceBindings",
            """{"type":"object","additionalProperties":{"type":"object","properties":{"endpoint":{"type":"string"},"port":{"type":["integer","null"]},"url":{"type":"string"},"secretRef":{"type":"string"}},"additionalProperties":false}}""",
            Description: "What it depends on, by handle: each resource's endpoint and the path its credential lives at.",
            DeclaredDefault: "{}",
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Spec)]);

    /// <summary>
    /// The components it calls, by name: each one's host, which the chart calls over HTTP on port 80.
    /// </summary>
    private static InputDeclaration Upstreams() =>
        new("upstreams", Labels,
            Description: "The components it calls, by name: each one's host, or a whole URL.",
            DeclaredDefault: "{}",
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Spec)]);

    /// <summary>The six inputs every resource module takes (see the modules' README).</summary>
    private static InputDeclaration[] ResourceModule(string engineVersion) =>
    [
        Reads("name", "resource.qualifiedName", required: true),
        new("size_class", SizeClass, DeclaredDefault: "\"small\"",
            Description: "What each class means is the module's decision. Defaults to the environment's tier.",
            Bindings: [InputBinding.Read(string.Empty, "environment.outputs.tier").WithProvider(InputProvider.Spec)]),
        // The qualified name, as the landing zone's own name: a resource finds its environment's group, vault and
        // outbound address by the names the landing zone derives from it.
        Reads("environment", "environment.qualifiedName", required: true),
        Reads("slot", "environment.slot.name"),
        new("tags", Labels,
            Bindings: [InputBinding.Literal(string.Empty, """{"managed-by":"lembos"}""")]),
        new("engine_version", Text,
            Description: "Pinned by the blueprint rather than chosen per resource.",
            Bindings: [InputBinding.Literal(string.Empty, $"\"{engineVersion}\"")])
    ];

    /// <summary>
    /// The inputs every Azure resource module takes: the AWS modules' without the engine's version, which each module
    /// pins itself, and the instance's marks, which azurerm cannot add to every resource as the AWS provider does
    /// (ADR005).
    /// </summary>
    private static InputDeclaration[] AzureResourceModule() =>
        [.. ResourceModule(engineVersion: "").Where(input => input.Name != "engine_version"), InstanceMarks()];

    /// <summary>The instance's marks, which an Azure module merges into every resource's tags (ADR005).</summary>
    private static InputDeclaration InstanceMarks() => Reads("instance_marks", "instance.marks", Labels);

    private static readonly OutputDeclaration[] ResourceOutputs =
    [
        new("resource_id", Text),
        new("endpoint", Text),
        new("port", """{"type":["number","null"]}"""),
        new("secret_ref", Text, "The path holding the credential. Never the credential.")
    ];

    /// <summary>The resource contract where a module keeps no credential, and says so with a null secret_ref.</summary>
    private static OutputDeclaration[] NoSecret(OutputDeclaration[] outputs) =>
    [
        .. outputs.Where(output => output.Name != "secret_ref"),
        new("secret_ref", NullableText, "Null: nothing is kept.")
    ];

    // ── Inputs ──

    private static readonly Dictionary<string, InputDeclaration[]> Inputs = new(StringComparer.Ordinal)
    {
        [Northwind.Service] =
        [
            Identity(),
            Image(),
            // The chart takes any number of replicas; the platform caps what a spec may ask for.
            Spec("replicas", """{"type":"integer","minimum":0}""", declaredDefault: "1") with
            {
                Limits = [new InputLimit(string.Empty, LimitKeyword.Maximum, "20")]
            },
            Spec("ports", Ports, description: "What the service listens on. A public port is given an ingress."),
            Config(),
            ResourceBindings(),
            Upstreams(),
            ChartSize(),
            Spec("autoscaling",
                """{"type":"object","properties":{"enabled":{"type":"boolean"},"minReplicas":{"type":"integer","minimum":1},"maxReplicas":{"type":"integer","minimum":1},"targetCPUUtilizationPercentage":{"type":"integer","minimum":1,"maximum":100}}}""",
                declaredDefault: """{"enabled":false,"minReplicas":1,"maxReplicas":10,"targetCPUUtilizationPercentage":80}"""),
            // Whether there is an ingress at all is the spec's; the class and the host default to the environment's.
            // The host names the slot: two slots of one environment share its domain, and one host in both sent
            // eu-west's address to whichever slot's load balancer answered first.
            new InputDeclaration("ingress",
                """{"type":"object","properties":{"enabled":{"type":"boolean"},"className":{"type":"string"},"host":{"type":"string"},"annotations":{"type":"object","additionalProperties":{"type":"string"}}}}""",
                Bindings:
                [
                    InputBinding.Supplied("enabled", InputProvider.Spec),
                    InputBinding.Read("className", "environment.outputs.ingressClass").WithProvider(InputProvider.Spec),
                    InputBinding.FromTemplate("host", "{{ component.name }}-{{ environment.slot.name }}.{{ environment.outputs.ingress_domain }}")
                        .WithProvider(InputProvider.Spec),
                    InputBinding.Supplied("annotations", InputProvider.Spec)
                ])
        ],

        [Northwind.Worker] =
        [
            Identity(),
            Image(),
            Spec("replicas", """{"type":"integer","minimum":0}""", declaredDefault: "1"),
            Spec("ports", Ports, declaredDefault: "[]", description: "Takes no ingress: a worker exposes metrics at most."),
            Config(),
            ResourceBindings(),
            Upstreams(),
            ChartSize(),
            Spec("terminationGracePeriodSeconds", """{"type":"integer","minimum":0}""", declaredDefault: "60",
                description: "How long the process gets to finish the message in flight."),
            Spec("autoscaling",
                """{"type":"object","properties":{"enabled":{"type":"boolean"},"minReplicas":{"type":"integer","minimum":0},"maxReplicas":{"type":"integer","minimum":1}}}""",
                declaredDefault: """{"enabled":false,"minReplicas":0,"maxReplicas":20}""")
        ],

        // Destroyed or replaced, the database takes a final snapshot only where its resource's retention asks for one.
        ["aws/postgres"] =
        [
            .. ResourceModule("16.4"),
            Reads("snapshot_before_destroy", "retention.snapshotBeforeDestroy", """{"type":"boolean"}""")
        ],

        ["aws/redis"] = ResourceModule("7.1"),

        // The foundation, built once and shared by every slot (ADR005): who it is comes from the context, and how
        // big a network and which Kubernetes are each environment's answer. Where it is built is too, as the region its
        // account's entry pins, which the module reads from its provider. Nothing here reads a slot — a slot is a
        // namespace on this cluster.
        [Northwind.LandingZone] =
        [
            Reads("name", "environment.qualifiedName", required: true),
            Reads("stage", "environment.stage", Stage, required: true),
            Environment("cidr_block", Text, "\"10.42.0.0/16\"", "The VPC's address space."),
            Environment("availability_zones", """{"type":"integer","minimum":2,"maximum":4}""", "2",
                "Two is the floor: a control plane will not come up in one zone."),
            Environment("kubernetes_version", Text, "\"1.31\""),
            Environment("ingress_domain", Text, "\"\"",
                "The zone this environment publishes under. A component's ingress host is built from it."),
            Environment("load_balancing", """{"enum":["controller","auto_mode"]}""", "\"controller\"",
                "What gives a component's Ingress its load balancer: a controller in the cluster, or EKS Auto Mode."),
            Reads("irsa_enabled", "target.supportsWorkloadIdentity", """{"type":"boolean"}"""),
            Environment("tags", Labels, "{}")
        ],

        ["azure/postgres"] = AzureResourceModule(),

        ["azure/redis"] = AzureResourceModule(),

        // The Azure twin. Its region is an input, because an Azure subscription has none and the provider takes none.
        // Workload identity and Entra sign-in are what a real subscription does and the emulator does not, read from
        // the target as the AWS landing zone reads IRSA.
        [Northwind.AzureLandingZone] =
        [
            Reads("name", "environment.qualifiedName", required: true),
            Reads("stage", "environment.stage", Stage, required: true),
            Environment("location", Text, description: "The Azure region everything here is built in."),
            Environment("cidr_block", Text, "\"10.50.0.0/16\"", "The virtual network's address space."),
            Environment("kubernetes_version", Text, "\"1.31\""),
            Environment("ingress_domain", Text, "\"\"",
                "The zone this environment publishes under. A component's ingress host is built from it."),
            Reads("workload_identity_enabled", "target.supportsWorkloadIdentity", """{"type":"boolean"}"""),
            Reads("entra_auth_enabled", "target.supportsWorkloadIdentity", """{"type":"boolean"}"""),
            Environment("tags", Labels, "{}"),
            InstanceMarks(),
            Environment("node_vm_size", Text,
                description: "The nodes' VM size, instead of the stage's, where the region or subscription does not offer it."),
            Environment("node_count", """{"type":"integer","minimum":1}""",
                description: "How many nodes, instead of the stage's. One 2-vCPU node holds little beyond AKS's own pods.")
        ]
    };

    /// <summary>
    /// What each slot builds on its environment's landing zone, keyed by the module. Read from the foundation's
    /// outputs, which only a slot level may read.
    /// </summary>
    private static readonly Dictionary<string, InputDeclaration[]> SlotInputs = new(StringComparer.Ordinal)
    {
        [Northwind.AzureSlotSubstrate] =
        [
            Reads("cluster_name", "environment.outputs.cluster_name", required: true),
            Reads("resource_group", "environment.outputs.resource_group", required: true),
            Reads("oidc_issuer", "environment.outputs.oidc_issuer"),
            new InputDeclaration("name", Text, Required: true,
                Description: "One namespace per slot, so two slots of one environment never collide on a cluster.",
                Bindings: [InputBinding.FromTemplate(string.Empty, "{{ environment.name }}-{{ environment.slot.name }}")]),
            Reads("slot", "environment.slot.name"),
            Reads("stage", "environment.stage", Stage),
            new InputDeclaration("labels", Labels,
                Bindings: [InputBinding.FromDerivation(string.Empty, "slotDimensions")]),
            Environment("quota",
                """{"type":"object","properties":{"requests_cpu":{"type":"string"},"requests_memory":{"type":"string"},"limits_cpu":{"type":"string"},"limits_memory":{"type":"string"},"pods":{"type":"integer"}}}""",
                "{}", "What this slot may consume of the shared cluster."),
            Environment("allowed_namespaces", """{"type":"array","items":{"type":"string"}}""", "[]",
                "Which other namespaces may reach this one. Empty means only itself."),
            InstanceMarks()
        ],

        ["aws/namespace"] =
        [
            Reads("cluster_name", "environment.outputs.cluster_name", required: true),
            Reads("cluster_endpoint", "environment.outputs.cluster_endpoint", required: true),
            Reads("cluster_ca", "environment.outputs.cluster_ca"),
            new InputDeclaration("name", Text, Required: true,
                Description: "One namespace per slot, so two slots of one environment never collide on a cluster.",
                Bindings: [InputBinding.FromTemplate(string.Empty, "{{ environment.name }}-{{ environment.slot.name }}")]),
            Reads("stage", "environment.stage", Stage),
            new InputDeclaration("labels", Labels,
                Bindings: [InputBinding.FromDerivation(string.Empty, "slotDimensions")]),
            Environment("quota",
                """{"type":"object","properties":{"requests_cpu":{"type":"string"},"requests_memory":{"type":"string"},"limits_cpu":{"type":"string"},"limits_memory":{"type":"string"},"pods":{"type":"integer"}}}""",
                "{}", "What this slot may consume of the shared cluster."),
            Environment("allowed_namespaces", """{"type":"array","items":{"type":"string"}}""", "[]",
                "Which other namespaces may reach this one. Empty means only itself.")
        ]
    };

    // ── Outputs ──

    /// <summary>
    /// How a component's address is reached from outside where its load balancer listens on another port than HTTP's
    /// own: ":4480", or empty. Answered by each environment, as the port is the installation's, not Terraform's.
    /// </summary>
    private static readonly OutputDeclaration IngressPortSuffix = new(
        "ingressPortSuffix", Text, "Appended to a component's host in its address: ':4480', or empty on port 80.",
        Source: new DeclaredOutput(sensitive: false));

    private static readonly Dictionary<string, OutputDeclaration[]> Outputs = new(StringComparer.Ordinal)
    {
        // A chart publishes nothing of its own, so each output is read after the apply. The chart names its
        // objects '<component namespace>-<component name>-<slot>'.
        [Northwind.Service] =
        [
            new OutputDeclaration("serviceName", Text,
                Source: new TemplateOutput("{{ component.namespace }}-{{ component.name }}-{{ environment.slot.name }}")),
            new OutputDeclaration("clusterEndpoint", Text, "The service's in-cluster DNS name.",
                Source: new TemplateOutput("{{ component.namespace }}-{{ component.name }}-{{ environment.slot.name }}.{{ release.namespace }}.svc.cluster.local")),
            new OutputDeclaration("ingressHost", Text, "Absent when no port is public.",
                Source: new ReferenceOutput(Output("values.ingress.host"))),
            // Where a person or a caller outside the cluster reaches it. Plain HTTP: the sample's load balancers carry no
            // certificate.
            new OutputDeclaration("url", Text, "The address it answers at from outside. Absent when no port is public.",
                Source: new TemplateOutput("http://{{ values.ingress.host }}{{ environment.outputs.ingressPortSuffix }}")),

            // Read from the cluster once the chart is installed: an address Kubernetes chose, which no template can say.
            new OutputDeclaration("clusterIp", Text, "The service's address inside the cluster, as Kubernetes gave it.",
                Source: new ExtractOutput(
                    "v1", "Service", "{{ component.namespace }}-{{ component.name }}-{{ environment.slot.name }}", ".spec.clusterIP"))
        ],

        [Northwind.Worker] =
        [
            new OutputDeclaration("deploymentName", Text,
                Source: new TemplateOutput("{{ component.namespace }}-{{ component.name }}-{{ environment.slot.name }}"))
        ],

        ["aws/postgres"] =
        [
            .. ResourceOutputs,
            new OutputDeclaration("read_endpoint", NullableText, "The replica, when the size class provisions one.")
        ],

        ["aws/redis"] =
        [
            .. ResourceOutputs,
            new OutputDeclaration("reader_endpoint", NullableText, "The replica, when the size class provisions one.")
        ],

        // The environment.outputs.* a slot level and every workload here read.
        ["azure/postgres"] = ResourceOutputs,

        ["azure/redis"] = ResourceOutputs,

        // What the Azure slots and resource modules read. It keeps no credential to its cluster, so its secret_ref is
        // null: the platform reaches the cluster by exchange (ADR011).
        [Northwind.AzureLandingZone] =
        [
            .. NoSecret(ResourceOutputs),
            new OutputDeclaration("region", Text, "Where everything here is built."),
            new OutputDeclaration("resource_group", Text, "What a slot and a resource find the environment's resources in."),
            new OutputDeclaration("tenant_id", Text),
            new OutputDeclaration("cluster_name", Text),
            new OutputDeclaration("cluster_endpoint", Text),
            new OutputDeclaration("cluster_ca", NullableText),
            new OutputDeclaration("oidc_issuer", Text, "Empty without workload identity."),
            new OutputDeclaration("key_vault_name", Text),
            new OutputDeclaration("outbound_ip", Text, "The one address the cluster reaches out from."),
            new OutputDeclaration("ingress_class", Text),
            new OutputDeclaration("ingress_domain", Text, "What a component's ingress host is built from."),
            new OutputDeclaration("tier", SizeClass, "The size class workloads here run at.", Source: new DeclaredOutput(sensitive: false)),
            new OutputDeclaration("ingressClass", Text, "The class the ingress controller answers to.",
                Source: new DeclaredOutput(sensitive: false)),
            IngressPortSuffix
        ],

        [Northwind.LandingZone] =
        [
            .. ResourceOutputs,
            new OutputDeclaration("vpc_id", Text),
            new OutputDeclaration("private_subnet_ids", """{"type":"array","items":{"type":"string"}}"""),
            new OutputDeclaration("public_subnet_ids", """{"type":"array","items":{"type":"string"}}"""),
            new OutputDeclaration("node_security_group_id", Text),
            new OutputDeclaration("region", Text, "Where the cluster is, which every slot's target is reached in."),
            new OutputDeclaration("cluster_name", Text, "What a deployment authenticates against."),
            new OutputDeclaration("cluster_endpoint", Text),
            new OutputDeclaration("cluster_ca", NullableText),
            new OutputDeclaration("oidc_issuer", Text),
            new OutputDeclaration("oidc_provider_arn", Text),
            new OutputDeclaration("irsa_role_arns", Labels),
            new OutputDeclaration("alb_dns_name", NullableText, "Null in Auto Mode, where each Ingress has its own load balancer."),
            new OutputDeclaration("alb_zone_id", NullableText),
            new OutputDeclaration("alb_security_group_id", Text),
            new OutputDeclaration("hosted_zone_id", Text),
            new OutputDeclaration("ingress_domain", Text, "What a component's ingress host is built from."),
            new OutputDeclaration("ingress_class", Text),
            new OutputDeclaration("kubeconfig_secret_ref", Text),

            // Answered by each environment rather than built: a convention the platform team chose per
            // environment, which every workload designed against this landing zone may read.
            new OutputDeclaration("tier", SizeClass, "The size class workloads here run at.", Source: new DeclaredOutput(sensitive: false)),
            new OutputDeclaration("ingressClass", Text, "The class the load balancer controller answers to.",
                Source: new DeclaredOutput(sensitive: false)),
            IngressPortSuffix
        ]
    };

    private static readonly Dictionary<string, OutputDeclaration[]> SlotOutputs = new(StringComparer.Ordinal)
    {
        // A slot keeps no secret, so its secret_ref is null. Its identity is empty without workload identity.
        [Northwind.AzureSlotSubstrate] =
        [
            .. NoSecret(ResourceOutputs),
            new OutputDeclaration("namespace", Text, "What a deployment into this slot is applied to."),
            new OutputDeclaration("service_account", Text),
            new OutputDeclaration("client_id", Text, "The slot's identity, which a chart's pods sign in as."),
            new OutputDeclaration("tenant_id", Text)
        ],

        ["aws/namespace"] =
        [
            .. ResourceOutputs,
            new OutputDeclaration("namespace", Text, "What a deployment into this slot is applied to."),
            new OutputDeclaration("service_account", Text)
        ]
    };

    private static ValueReference Output(string written) =>
        ValueVocabulary.TryResolveOutputReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException($"'{written}': {error}");
}
