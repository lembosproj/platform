using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>
/// Where the sample organisation's things really are: their source on GitHub, their packages in its registry.
/// </summary>
/// <remarks>
/// The sample describes software that exists in the <c>lembosproj/northwind</c> repository, so "where is the source" is
/// answered by a click. Only entities with a real place to point at are linked: business domains and software systems
/// have no repository of their own, and a link that invents one reads as a broken platform.
/// <para>
/// A blueprint version is a package version in the registry, pushed by the repository's workflow for a tag
/// <c>charts/{chart}/v{version}</c> or <c>modules/{cloud}/{module}/v{version}</c>. The seed pins the manifest digest each push produced (<c>Northwind</c>),
/// and <c>ArtifactFetcherTests</c> checks every pin against <c>ghcr.io</c>, so pushing a version again means updating
/// both.
/// </para>
/// </remarks>
internal static class SampleSources
{
    public const string Repository = "https://github.com/lembosproj/northwind";

    /// <summary>
    /// Where the repository publishes. Every path starts with the repository's own name, which keeps the sample's
    /// packages apart from anything else the organisation publishes.
    /// </summary>
    private const string Registry = "ghcr.io/lembosproj/northwind";

    public const string ChartsRegistry = $"oci://{Registry}/charts";

    /// <summary>
    /// Where every Terraform module is a package of its own: an OpenTofu module package, one zip layer.
    /// </summary>
    public const string ModulesRegistry = $"oci://{Registry}/modules";

    /// <summary>
    /// What each module's <c>versions.tf</c> requires, as a check reads it (ADR011). The namespace module configures
    /// its cluster itself, from the outputs of its landing zone, so it is given only its account.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ProviderRequirement>> ModuleProviders =
        new Dictionary<string, IReadOnlyList<ProviderRequirement>>(StringComparer.Ordinal)
        {
            ["aws-landing-zone"] = [new TargetedProviderRequirement("aws", "hashicorp/aws"),
                new CredentiallessProviderRequirement("tls", "hashicorp/tls")],
            ["aws/namespace"] = [new TargetedProviderRequirement("aws", "hashicorp/aws"),
                new ModuleConfiguredProviderRequirement("kubernetes", "hashicorp/kubernetes")],
            ["aws-postgres"] = [new TargetedProviderRequirement("aws", "hashicorp/aws"),
                new CredentiallessProviderRequirement("random", "hashicorp/random")],
            ["aws-redis"] = [new TargetedProviderRequirement("aws", "hashicorp/aws")]
        };

    /// <summary>Where a file in the apps repository is served as its own bytes, not as a GitHub page.</summary>
    /// <remarks>
    /// The reader's browser fetches and parses it, so it must be the raw file. The raw host also sends
    /// <c>Access-Control-Allow-Origin: *</c>, which the explorer in the browser needs.
    /// </remarks>
    private const string RawApps =
        "https://raw.githubusercontent.com/lembosproj/northwind/refs/heads/main/apps";

    private const string Tree = $"{Repository}/tree/main";

    /// <summary>Which archetype implements a component, keyed by the blueprint it declares.</summary>
    /// <remarks>
    /// Every component resolves to one of two directories on purpose: the platform cares which blueprint built a
    /// component, not what it computes.
    /// </remarks>
    private static readonly Dictionary<string, string> ArchetypeByBlueprint = new(StringComparer.Ordinal)
    {
        ["platform/helm-service"] = "src/Northwind.WebService",
        ["platform/helm-worker"] = "src/Northwind.Worker"
    };

    /// <summary>One component's build: the repository it is published under, its tag, and its bytes.</summary>
    /// <remarks>
    /// <c>Artifacts</c> is unique on <c>(Repository, Digest)</c>, so the publish copies each archetype's build into a
    /// repository per component: the same digest under a different name. So every component with a spec has a build of
    /// its own to release.
    /// </remarks>
    /// <param name="Digest">
    /// The artifact's identity, read from the registry, not written by hand. A wrong digest is noticed only when a
    /// cluster refuses to pull it.
    /// </param>
    public sealed record ComponentImage(string Repository, string Tag, string Digest);

    /// <summary>
    /// The commit the sample's images were built from. One workflow run, started by the tag <c>apps/v1.2.0</c>,
    /// published them all.
    /// </summary>
    public const string AppsCommit = "e2e52082c463551ec86c8eee73c41d86384590a2";

    /// <summary>The version the images were published as, and the tag they carry.</summary>
    public const string AppsVersion = "1.0.0";

    public const string AppsTag = $"apps/v{AppsVersion}";

    /// <summary>
    /// The URL of the workflow run that published them, so a reader can trace a build back to the pipeline.
    /// </summary>
    public const string AppsPublishRun = $"{Repository}/actions/runs/45518108895";

    /// <summary>The web service archetype's build, which each web service component's repository holds.</summary>
    private const string WebServiceDigest = "sha256:9fc9e6c4748d8d2c92202a7897c511f24445e9ad0f9adbd35bfcd33a3c7ce229";

    /// <summary>The worker archetype's build, which each worker component's repository holds.</summary>
    private const string WorkerDigest = "sha256:2f7cf3f9c5eea0e669e81488d43ee5c9a04e7487046e8c9e969cbffb73657ff6";

    /// <summary>Where each component's build is, by the component.</summary>
    /// <remarks>
    /// Every digest here was read from <c>ghcr.io</c>, and the tag is one the publish workflow produced. A chart pins
    /// <c>image.digest</c> over its tag, so a wrong digest gives a rollout that renders and then cannot pull. The
    /// experimental component has no build: it has no spec, so nothing would release it.
    /// </remarks>
    private static readonly Dictionary<string, ComponentImage> ImageByComponent = new(StringComparer.Ordinal)
    {
        ["ordering/order-api"] = new ComponentImage(ImageRepository("order-api"), AppsVersion, WebServiceDigest),
        ["ordering/order-event-publisher"] = new ComponentImage(ImageRepository("order-event-publisher"), AppsVersion, WorkerDigest),
        ["checkout/checkout-bff"] = new ComponentImage(ImageRepository("checkout-bff"), AppsVersion, WebServiceDigest),
        ["checkout/cart-service"] = new ComponentImage(ImageRepository("cart-service"), AppsVersion, WebServiceDigest)
    };

    private static string ImageRepository(string component) => $"{Registry}/apps/{component}";

    /// <summary>
    /// An archetype's build digest, by the blueprint that deploys it. Each of its components' builds holds these bytes.
    /// </summary>
    public static string? ArchetypeDigest(string blueprintName) => blueprintName switch
    {
        "platform/helm-service" => WebServiceDigest,
        "platform/helm-worker" => WorkerDigest,
        _ => null
    };

    public static ComponentImage? ImageFor(string componentName) => ImageByComponent.GetValueOrDefault(componentName);

    /// <summary>The archetype a component is built from, when its blueprint names one.</summary>
    public static EntityLink? ForComponent(string blueprintName) =>
        ArchetypeByBlueprint.TryGetValue(blueprintName, out var path)
            ? new EntityLink($"{Tree}/apps/{path}", "Source", "code", "source")
            : null;

    /// <summary>The package a blueprint's artifact is, under its tool's registry path.</summary>
    /// <remarks>
    /// A chart is named for what it deploys, and its blueprint for how. The <c>helm-</c> prefix is noise in a registry
    /// path that holds only charts. A module sits in a folder for its cloud, which its blueprint names first:
    /// <c>aws-landing-zone</c> is <c>aws/landing-zone</c>. A slot level's module is named by its path already.
    /// </remarks>
    /// <param name="name">The last segment of the blueprint's qualified name, or a slot level's module path.</param>
    public static string PackageFor(BlueprintToolType tool, string name) =>
        tool == BlueprintToolType.Helm
            ? name.StartsWith(HelmPrefix, StringComparison.Ordinal) ? name[HelmPrefix.Length..] : name
            : name.Contains('/') ? name
            : Clouds.FirstOrDefault(cloud => name.StartsWith($"{cloud}-", StringComparison.Ordinal)) is { } folder
                ? $"{folder}/{name[(folder.Length + 1)..]}"
                : name;

    private const string HelmPrefix = "helm-";

    /// <summary>The clouds the sample's modules are kept a folder each for.</summary>
    private static readonly string[] Clouds = ["aws", "azure"];

    /// <summary>
    /// The Terraform module a resource is provisioned from, named after the last segment of the resource's blueprint.
    /// </summary>
    public static EntityLink? ForResource(string blueprintName) =>
        LastSegment(blueprintName) is { Length: > 0 } module
            ? new EntityLink($"{Tree}/modules/{PackageFor(BlueprintToolType.Terraform, module)}", "Module", "code", "source")
            : null;

    /// <summary>Where an API's contracts are kept: the directory, not one version.</summary>
    public static EntityLink ForApi(string apiName) =>
        new($"{Tree}/apps/specs/{apiName}", "Contracts", "code", "source");

    /// <summary>One published version's document itself, not a page about it.</summary>
    /// <remarks>
    /// The Api detail page uses this one value for the explorer's fetch and for "open the source document". The fetch
    /// needs the raw URL, so a person who follows the link gets the document as plain text.
    /// </remarks>
    public static string SpecUrl(string apiName, string versionTag, ApiType type) =>
        $"{RawApps}/specs/{apiName}/{versionTag}{SpecFormats.ExtensionFor(type)}";

    private static string? LastSegment(string qualifiedName)
    {
        var slash = qualifiedName.LastIndexOf('/');
        return slash < 0 ? qualifiedName : qualifiedName[(slash + 1)..];
    }
}
