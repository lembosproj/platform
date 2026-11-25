using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>The shape of a sample organization, stated as data rather than as code that writes rows.</summary>
/// <remarks>
/// Every reference between these records is by qualified name, the string a person would type. The seeder resolves each
/// name to the id it made, and fails at startup on a name that resolves to nothing. Public because the integration
/// tests assert against it rather than against their own copy.
/// </remarks>
public static class SampleCatalog
{
    /// <summary>An organizational unit. <paramref name="Parent"/> names another group, or null at the root.</summary>
    public sealed record Group(string Name, string? Parent, string Description);

    /// <summary>A person, in the team they belong to.</summary>
    /// <param name="Role">The built-in role they are invited with, by name.</param>
    /// <param name="AlsoIn">A group above their team they are also a member of, so they reach what all of it owns.</param>
    public sealed record User(
        string Name, string Mailbox, string Group, string Role = BuiltInRoles.ContributorName, string? AlsoIn = null);

    /// <summary>A blueprint and the one version the sample publishes for it.</summary>
    /// <param name="Digest">The manifest digest the version's tag resolves to, which the artifact source pins.</param>
    /// <param name="VersionTag">
    /// The version the platform resolves to: the newest that is published and can be fetched.
    /// </param>
    /// <param name="Superseded">
    /// Versions published before <paramref name="VersionTag"/> and no longer the one to choose, oldest first.
    /// </param>
    /// <param name="StagedVersion">A version drafted and not yet published.</param>
    /// <param name="SlotLevel">
    /// For an environment blueprint: the module each slot builds on top of this one, carried in this version as its
    /// slot level.
    /// </param>
    /// <param name="DriftIgnores">What a module's drift check does not count, in each of its versions.</param>
    /// <param name="RunsOn">
    /// For a component or resource blueprint: the environment blueprints it runs on, by name. A chart runs on either
    /// landing zone's cluster; a module only in its own cloud.
    /// </param>
    public sealed record Blueprint(
        string Name,
        BlueprintType Type,
        BlueprintToolType Tool,
        string ToolVersion,
        string VersionTag,
        string Digest,
        string OwnerGroup,
        string Description,
        SupersededVersion[]? Superseded = null,
        string? StagedVersion = null,
        string? StagedDigest = null,
        SlotModule? SlotLevel = null,
        Generation[]? Generates = null,
        bool StateInBucket = false,
        ResourceDriftIgnore[]? DriftIgnores = null,
        string[]? RunsOn = null);

    /// <summary>
    /// An environment blueprint's slot level: a module package of its own, at its own tag and digest.
    /// </summary>
    public sealed record SlotModule(string Module, string VersionTag, string Digest);

    /// <summary>
    /// One target an environment blueprint generates: where, what, how, and the source of each field.
    /// </summary>
    /// <param name="EmulatorMethod">
    /// The method used instead where the sample's parent target is an emulator, which cannot do what
    /// <paramref name="Method"/> needs: an emulated AKS cluster has no Entra sign-in.
    /// </param>
    public sealed record Generation(
        EnvironmentLevel Level,
        ExecutionTargetType Type,
        CredentialMethod Method,
        (string Field, string Reference)[] Connection,
        CredentialMethod? EmulatorMethod = null);

    /// <summary>A version that was published and is no longer the one to choose.</summary>
    /// <remarks>
    /// The sample has both ways this happens. Deprecated is discouraged and still resolves, so anything pinned to it
    /// keeps working. Withdrawn is out of service, and anything still pinned to it is a finding.
    /// </remarks>
    /// <param name="Status">Deprecated or Withdrawn, the only states a published version reaches.</param>
    /// <param name="Available">
    /// Whether the artifact can still be fetched. This is independent of <paramref name="Status"/>: both statuses occur
    /// with either answer.
    /// </param>
    /// <param name="Digest">
    /// The manifest digest its tag resolves to. Null only where the version is not <paramref name="Available"/>: a tag
    /// that was never pushed has no digest, and the sample never invents one.
    /// </param>
    public sealed record SupersededVersion(
        string VersionTag,
        VersionStatus Status,
        string Reason,
        bool Available = true,
        string? Digest = null);

    /// <summary>A cloud account or a cluster the platform is connected to.</summary>
    /// <param name="Capabilities">
    /// Qualitative claims only. Whether a blueprint can run here follows from <paramref name="Type"/> and the
    /// blueprint's tool, and is never tagged.
    /// </param>
    public sealed record ExecutionTarget(
        string Name,
        ExecutionTargetType Type,
        string OwnerGroup,
        string[] Capabilities,
        string Description,
        string? AccountId = null);

    /// <summary>
    /// An area of the business, or a capability within one. <paramref name="Parent"/> must be broader.
    /// </summary>
    public sealed record BusinessDomain(
        string Name,
        BusinessDomainType Type,
        string? Parent,
        string OwnerGroup,
        string Description);

    public sealed record SoftwareSystem(
        string Name,
        string BusinessDomain,
        string OwnerGroup,
        string Description,
        string[] Tags);

    /// <summary>An interface. Its specification is carried by URL, not inline.</summary>
    /// <param name="SpecVersions">
    /// Every published version, oldest first. The seed deprecates all but the last, so a consumer of an earlier
    /// contract can see what it agreed to.
    /// </param>
    public sealed record Api(
        string Name,
        ApiType Type,
        LifecycleStage Lifecycle,
        string SoftwareSystem,
        string OwnerGroup,
        string[] SpecVersions,
        string Description,
        string[] Tags);

    /// <summary>
    /// Something provisioned rather than deployed. <paramref name="DependsOn"/> may name only other resources: the
    /// aggregate refuses anything else, because a resource is not code and cannot call an API.
    /// </summary>
    public sealed record Resource(
        string Name,
        string Blueprint,
        string SoftwareSystem,
        string OwnerGroup,
        string Description,
        string[] Tags,
        string[] DependsOn);

    /// <summary>A deployable unit.</summary>
    /// <remarks>
    /// <paramref name="DependsOn"/> mixes components and resources in one list. The seeder works out which each name
    /// is, so nobody has to keep two lists right by hand.
    /// </remarks>
    public sealed record Component(
        string Name,
        string Blueprint,
        LifecycleStage Lifecycle,
        string SoftwareSystem,
        string? Parent,
        string OwnerGroup,
        string Description,
        string[] Tags,
        string[] Provides,
        string[] Consumes,
        string[] DependsOn);

    /// <summary>A subdivision of an environment. Dimensions are <c>key=value</c>, one value per key.</summary>
    /// <param name="Inputs">
    /// What this slot supplies to its environment blueprint's slot level, as <c>name</c> to JSON. Never to the
    /// foundation, which every slot in the same placement shares.
    /// </param>
    public sealed record Slot(
        string Name,
        string[] Dimensions,
        (string Name, string Json)[]? Inputs = null);

    /// <summary>An environment, and the landing zone its slots sit on.</summary>
    /// <param name="Blueprint">
    /// The environment blueprint it is built from: the landing zone that every slot in the same placement shares, what
    /// each slot builds on it, and the targets they generate.
    /// </param>
    /// <param name="Inputs">
    /// What this environment supplies to its blueprint's foundation, as <c>name</c> to JSON. Declared here rather than
    /// per slot, because slots that share a placement share the landing zone.
    /// </param>
    /// <param name="Outputs">
    /// The authored half of <c>environment.outputs.*</c>, as <c>name</c> to JSON. The foundation's provision produces
    /// the other half.
    /// </param>
    /// <param name="Region">
    /// The region its account's entry pins. Every provider block in the environment is given it, and its landing zone
    /// reads it from its provider. None for a target whose provider takes no region, as an Azure subscription's.
    /// </param>
    /// <param name="Target">The registered target it is built in, by name.</param>
    public sealed record Environment(
        string Name,
        EnvironmentType Type,
        EnvironmentStage Stage,
        string OwnerGroup,
        string Description,
        Slot[] Slots,
        string Blueprint,
        (string Name, string Json)[]? Inputs = null,
        (string Name, string Json)[]? Outputs = null,
        string? Region = null,
        string Target = "");
}
