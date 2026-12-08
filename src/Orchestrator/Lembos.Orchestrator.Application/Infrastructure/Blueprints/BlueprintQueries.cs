using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// ── Read models ──

/// <summary>
/// How a level is to be applied: the tool, the pinned version and, for Terraform, where the level keeps its state. A
/// reader gets one shape per tool instead (<see cref="BlueprintToolModel"/>), which also carries what was read from the
/// artifact.
/// </summary>
/// <param name="State">
/// Where a Terraform level keeps its state. Null means the platform keeps it. Refused for a chart.
/// </param>
public sealed record ToolChoiceDto(string Type, string? Version = null, TerraformStateDto? State = null);

/// <summary>
/// Where a Terraform level keeps its state, as an author writes it. Each type takes only its own fields.
/// </summary>
/// <param name="Type">
/// A <c>TerraformStateType</c> value: <c>Platform</c>, <c>S3</c>, <c>Kubernetes</c>, <c>AzureRm</c> or <c>Gcs</c>.
/// </param>
/// <param name="Key">
/// The key of the target that keeps it — <c>aws</c>, <c>kubernetes.ops</c>. Null for the platform.
/// </param>
/// <param name="Prefix">S3, AzureRm and Gcs only: where in the bucket or container the level's state sits.</param>
/// <param name="LockTable">
/// S3 only: the DynamoDB table the state is locked in, when it is not the platform's default table.
/// </param>
/// <param name="Lockfile">S3 only: locked by the bucket's own conditional writes rather than by a table.</param>
/// <param name="Namespace">Kubernetes only: the namespace its Secret is kept in.</param>
public sealed record TerraformStateDto(
    string Type,
    string? Key = null,
    string? Prefix = null,
    string? LockTable = null,
    bool Lockfile = false,
    string? Namespace = null);

/// <summary>
/// Where one input, or one member of it, comes from — the side that provides it, what the blueprint answers there, or
/// both (ADR014).
/// </summary>
/// <param name="Path">The member's dotted path, relative to the input. Empty for the input itself.</param>
/// <param name="Provider">
/// An <c>InputProvider</c>: <c>Spec</c> or <c>Environment</c>, or null when nobody may supply it. With an answer, the
/// answer is a default that this side may change. Without an answer, this side must give a value.
/// </param>
/// <param name="Expression">What the blueprint answers. Null when a side alone supplies it.</param>
public sealed record InputBindingDto(string Path, string? Provider, ValueExpressionModel? Expression);

/// <summary>
/// One input a level of a blueprint version takes, as an editor reads it — named by its tool, which says the level.
/// </summary>
/// <param name="TypeSchema">
/// The tool's type for this input alone, as its import brings it. It is a JSON Schema fragment, so an editor can pick a
/// field for it.
/// </param>
/// <param name="DeclaredDefault">
/// What the module uses when nothing is sent. It is for information only, and the platform never sends it.
/// </param>
/// <param name="Providers">
/// The <c>InputProvider</c>s that supply some path of it. Each binding says which one supplies its path. Empty when the
/// blueprint answers all of it.
/// </param>
/// <param name="Value">What the blueprint answers, rendered for a reader. Null when it answers nothing.</param>
/// <param name="EnvironmentBoundPaths">
/// The member paths where the blueprint reads something that differs per environment, and the type does not limit the
/// values to a fixed set. So a spec author must not write a literal there. An editor uses this to avoid offering a
/// field that the server would always refuse.
/// </param>
/// <param name="Limits">The limits the blueprint puts on the input beyond its type (ADR014).</param>
/// <param name="CheckedTypeSchema">
/// The type a value must match: the tool's type with the limits written into it. A form for a value is built from it.
/// </param>
public sealed record InputDefinitionDto(
    string Name,
    string? TypeSchema,
    bool Required,
    string? Description,
    string? DeclaredDefault,
    IReadOnlyList<string> Providers,
    IReadOnlyList<InputBindingDto> Bindings,
    string? Value,
    IReadOnlyList<EnvironmentBoundPathDto> EnvironmentBoundPaths,
    IReadOnlyList<InputLimitDto> Limits,
    string? CheckedTypeSchema);

/// <summary>One limit the blueprint puts on a place of an input.</summary>
/// <param name="Path">
/// Relative to the input: empty for the input itself, a member's dotted path, or <c>[]</c> for a list's items.
/// </param>
/// <param name="Keyword">A <c>LimitKeyword</c>: <c>MaxLength</c>, <c>Enum</c>…</param>
/// <param name="Word">The keyword as JSON Schema writes it: <c>maxLength</c>.</param>
/// <param name="Value">Its value as JSON.</param>
public sealed record InputLimitDto(string Path, string Keyword, string Word, string Value);

/// <summary>
/// One member path a spec author must not write a literal into, and what the blueprint reads there
/// instead.
/// </summary>
/// <param name="Path">Relative to the input — empty for the input itself, <c>host</c> for a member.</param>
/// <param name="Reads">
/// What the blueprint reads there, in the form an author writes it. It is shown rather than only counted, because an
/// author cannot act on "you cannot type here" when it does not say what fills the place instead.
/// </param>
public sealed record EnvironmentBoundPathDto(string Path, string Reads);

/// <summary>
/// One output a level of a blueprint version promises, named by its tool, and where its value comes from.
/// </summary>
public sealed record OutputDefinitionDto(
    string Name,
    string? TypeSchema,
    string? Description,
    OutputSourceModel Source);

/// <summary>What an environment blueprint version answers for an output name it stopped publishing.</summary>
/// <param name="Fallback">As written: <c>outputs.&lt;name&gt;</c>, or a JSON literal.</param>
public sealed record OutputFallbackDto(string Name, string Fallback);

/// <summary>A slot dimension an environment blueprint version requires of every slot.</summary>
public sealed record DimensionDefinitionDto(string Name, string? Description);

/// <summary>
/// How a level is built and applied: its artifact and build, each tool's own fields, and what the level takes and
/// returns. Read it with a fragment per tool.
/// </summary>
/// <param name="Source">Null on a draft whose source has not been saved yet.</param>
/// <param name="Version">The pinned tool version. Null when the platform's default is used.</param>
/// <param name="Inputs">What the level takes, in the order an author reads them.</param>
/// <param name="Outputs">What the level returns, in the order an author reads them.</param>
public abstract record BlueprintToolModel(
    BlueprintArtifactSourceModel? Source,
    string? Version,
    IReadOnlyList<InputDefinitionDto> Inputs,
    IReadOnlyList<OutputDefinitionDto> Outputs)
{
    public abstract BlueprintToolType Type { get; }
}

/// <summary>What every module tool holds, read with one fragment whichever tool applies the module.</summary>
/// <param name="Providers">
/// What its module needs of providers, as a check last read it. It is read from the module and never written. Null
/// before any reading.
/// </param>
/// <param name="State">Where it keeps its state.</param>
/// <param name="RunsUnder">
/// The key of the target the tool works against. It is the state's key, or else the first target the module reaches.
/// Null when it reaches no target.
/// </param>
/// <param name="DriftIgnores">The attributes a drift check does not count in the module's resources (ADR005).</param>
public abstract record ModuleToolModel(
    BlueprintArtifactSourceModel? Source,
    string? Version,
    ProviderReadingModel? Providers,
    TerraformStateModel State,
    string? RunsUnder,
    IReadOnlyList<ResourceDriftIgnoreModel> DriftIgnores,
    IReadOnlyList<InputDefinitionDto> Inputs,
    IReadOnlyList<OutputDefinitionDto> Outputs) : BlueprintToolModel(Source, Version, Inputs, Outputs);

/// <summary>A module applied with Terraform.</summary>
public sealed record TerraformToolModel(
    BlueprintArtifactSourceModel? Source,
    string? Version,
    ProviderReadingModel? Providers,
    TerraformStateModel State,
    string? RunsUnder,
    IReadOnlyList<ResourceDriftIgnoreModel> DriftIgnores,
    IReadOnlyList<InputDefinitionDto> Inputs,
    IReadOnlyList<OutputDefinitionDto> Outputs)
    : ModuleToolModel(Source, Version, Providers, State, RunsUnder, DriftIgnores, Inputs, Outputs)
{
    public override BlueprintToolType Type => BlueprintToolType.Terraform;
}

/// <summary>A module applied with OpenTofu.</summary>
public sealed record OpenTofuToolModel(
    BlueprintArtifactSourceModel? Source,
    string? Version,
    ProviderReadingModel? Providers,
    TerraformStateModel State,
    string? RunsUnder,
    IReadOnlyList<ResourceDriftIgnoreModel> DriftIgnores,
    IReadOnlyList<InputDefinitionDto> Inputs,
    IReadOnlyList<OutputDefinitionDto> Outputs)
    : ModuleToolModel(Source, Version, Providers, State, RunsUnder, DriftIgnores, Inputs, Outputs)
{
    public override BlueprintToolType Type => BlueprintToolType.OpenTofu;
}

/// <param name="DriftIgnores">The fields a drift check does not count in the chart's objects (ADR005).</param>
public sealed record HelmToolModel(
    BlueprintArtifactSourceModel? Source,
    string? Version,
    IReadOnlyList<ObjectDriftIgnoreModel> DriftIgnores,
    IReadOnlyList<InputDefinitionDto> Inputs,
    IReadOnlyList<OutputDefinitionDto> Outputs)
    : BlueprintToolModel(Source, Version, Inputs, Outputs)
{
    public override BlueprintToolType Type => BlueprintToolType.Helm;
}

/// <summary>Fields a chart's drift check does not count in one kind of object, or in one object.</summary>
/// <param name="Name">One object of that kind, by name. Null means every object of that kind.</param>
/// <param name="Paths">Each field as a JSON pointer into the object: <c>/spec/replicas</c>.</param>
public sealed record ObjectDriftIgnoreModel(string Kind, string? Name, IReadOnlyList<string> Paths);

/// <summary>
/// Attributes a module's drift check does not count in every resource of one type, or in one resource.
/// </summary>
/// <param name="Type">The resource type: <c>aws_autoscaling_group</c>.</param>
/// <param name="Address">
/// One resource of that type, as the drift report names it. A step of the address written without its key covers each
/// key. Null means every resource of the type.
/// </param>
/// <param name="Attributes">
/// Each attribute as <c>ignore_changes</c> names it: <c>desired_capacity</c>, <c>tags_all["team"]</c>.
/// </param>
public sealed record ResourceDriftIgnoreModel(string Type, string? Address, IReadOnlyList<string> Attributes);

/// <summary>Where a Terraform level keeps its state, one shape per backend.</summary>
public abstract record TerraformStateModel
{
    public abstract TerraformStateType Type { get; }

    public static TerraformStateModel From(TerraformState state) => state switch
    {
        S3State s3 => new S3StateModel(
            s3.Key.ToString(),
            s3.Lock switch
            {
                DynamoTableLock table => new DynamoTableLockModel(table.Table),
                _ => new LockfileLockModel()
            },
            s3.Prefix),
        KubernetesState kubernetes => new KubernetesStateModel(kubernetes.Key.ToString(), kubernetes.Namespace),
        AzureRmState azure => new AzureRmStateModel(azure.Key.ToString(), azure.Prefix),
        GcsState gcs => new GcsStateModel(gcs.Key.ToString(), gcs.Prefix),
        _ => new PlatformStateModel()
    };
}

public sealed record PlatformStateModel : TerraformStateModel
{
    public override TerraformStateType Type => TerraformStateType.Platform;
}

/// <param name="Key">The key of the AWS account that keeps it — <c>aws</c>.</param>
public sealed record S3StateModel(string Key, S3StateLockModel Lock, string? Prefix) : TerraformStateModel
{
    public override TerraformStateType Type => TerraformStateType.S3;
}

/// <param name="Key">The key of the cluster that keeps it — <c>kubernetes.ops</c>.</param>
public sealed record KubernetesStateModel(string Key, string? Namespace) : TerraformStateModel
{
    public override TerraformStateType Type => TerraformStateType.Kubernetes;
}

/// <param name="Key">The key of the Azure subscription that keeps it — <c>azurerm</c>.</param>
public sealed record AzureRmStateModel(string Key, string? Prefix) : TerraformStateModel
{
    public override TerraformStateType Type => TerraformStateType.AzureRm;
}

/// <param name="Key">The key of the GCP project that keeps it — <c>gcp</c>.</param>
public sealed record GcsStateModel(string Key, string? Prefix) : TerraformStateModel
{
    public override TerraformStateType Type => TerraformStateType.Gcs;
}

/// <summary>How S3 state is locked, one shape per way.</summary>
public abstract record S3StateLockModel
{
    public abstract S3StateLockType Type { get; }
}

public sealed record DynamoTableLockModel(string Table) : S3StateLockModel
{
    public override S3StateLockType Type => S3StateLockType.DynamoTable;
}

public sealed record LockfileLockModel : S3StateLockModel
{
    public override S3StateLockType Type => S3StateLockType.Lockfile;
}

/// <summary>
/// What a reading found that a level's module needs of providers. There is one shape per outcome: every requirement,
/// or why the module could not be read (ADR011).
/// </summary>
/// <param name="ReadFrom">The coordinate read, as the level's source writes it.</param>
public abstract record ProviderReadingModel(string ReadFrom, string Digest)
{
    public abstract ProviderReadingType Type { get; }
}

public sealed record ProvidersReadModel(string ReadFrom, string Digest, IReadOnlyList<ProviderRequirementModel> Requirements)
    : ProviderReadingModel(ReadFrom, Digest)
{
    public override ProviderReadingType Type => ProviderReadingType.Read;
}

public sealed record ProvidersUnreadableModel(string ReadFrom, string Digest, string Reason)
    : ProviderReadingModel(ReadFrom, Digest)
{
    public override ProviderReadingType Type => ProviderReadingType.Unreadable;
}

/// <summary>
/// A provider configuration a level's module needs. There is one shape per way the platform answers it, so only the
/// targeted shape says which target and key (ADR011).
/// </summary>
/// <param name="Source">The registry source, as one name across registries — <c>hashicorp/aws</c>.</param>
public abstract record ProviderRequirementModel(string LocalName, string Source, string? Alias)
{
    public abstract ProviderRequirementType Type { get; }
}

/// <param name="Key">The key an environment answers it under — <c>azure</c> for <c>azurerm</c>.</param>
public sealed record TargetedProviderRequirementModel(
    string LocalName,
    string Source,
    string? Alias,
    ExecutionTargetType TargetType,
    string Key) : ProviderRequirementModel(LocalName, Source, Alias)
{
    public override ProviderRequirementType Type => ProviderRequirementType.Targeted;
}

public sealed record CredentiallessProviderRequirementModel(string LocalName, string Source, string? Alias)
    : ProviderRequirementModel(LocalName, Source, Alias)
{
    public override ProviderRequirementType Type => ProviderRequirementType.Credentialless;
}

public sealed record ModuleConfiguredProviderRequirementModel(string LocalName, string Source, string? Alias)
    : ProviderRequirementModel(LocalName, Source, Alias)
{
    public override ProviderRequirementType Type => ProviderRequirementType.ModuleConfigured;
}

public sealed record UnsupportedProviderRequirementModel(string LocalName, string Source, string? Alias)
    : ProviderRequirementModel(LocalName, Source, Alias)
{
    public override ProviderRequirementType Type => ProviderRequirementType.Unsupported;
}

/// <summary>
/// A coordinate proposed for a draft and not yet confirmed: the source it would become once a check finds it.
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: which level's source it would become.</param>
/// <param name="RequestedAt">When its check was asked for. Set while the check has not answered.</param>
/// <param name="Status">What the last check of it found, when a check has answered and refused it.</param>
public sealed record BlueprintCandidateSourceDto(
    string? Level,
    BlueprintArtifactSourceModel Source,
    DateTimeOffset? RequestedAt,
    BlueprintVersionAvailability? Status,
    string? Message,
    DateTimeOffset? CheckedAt);

/// <summary>
/// One version of a blueprint. There is a type per blueprint type, for what only that type's versions hold. Read it
/// with a fragment per type.
/// </summary>
/// <param name="Tool">What it builds and how — the foundation, for an environment blueprint.</param>
public abstract record BlueprintVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    BlueprintToolModel Tool,
    BlueprintVersionAvailability AvailabilityStatus,
    DateTimeOffset? AvailabilityCheckedAt,
    string? AvailabilityMessage,
    string? ResolvedDigest,
    bool IsRunnable,
    bool HasDigestMismatch,
    string? Description,
    bool IsLatestRunnable,
    DateTimeOffset? CheckRequestedAt,
    BlueprintCandidateSourceDto? Candidate)
{
    /// <summary>Who started it and when, who published it when, and why it was deprecated or withdrawn.</summary>
    public VersionAuditDto? Audit { get; init; }
}

/// <param name="SlotTool">What it builds at each slot. Null when the foundation alone serves the slots.</param>
/// <param name="OutputFallbacks">Its answers for names it stopped publishing.</param>
/// <param name="Dimensions">The slot dimensions it requires of every slot.</param>
/// <param name="FoundationArtifact">
/// What the last check found of the foundation's artifact on its own. Null when it was never checked. The version's
/// <c>availabilityStatus</c> is the single answer, made from both levels.
/// </param>
/// <param name="SlotArtifact">
/// What the last check found of the slot level's artifact. Null when it was never checked, or when there is no slot
/// level.
/// </param>
public sealed record EnvironmentBlueprintVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    BlueprintToolModel Tool,
    BlueprintVersionAvailability AvailabilityStatus,
    DateTimeOffset? AvailabilityCheckedAt,
    string? AvailabilityMessage,
    string? ResolvedDigest,
    bool IsRunnable,
    bool HasDigestMismatch,
    string? Description,
    bool IsLatestRunnable,
    DateTimeOffset? CheckRequestedAt,
    BlueprintCandidateSourceDto? Candidate,
    BlueprintToolModel? SlotTool,
    IReadOnlyList<TargetGenerationDto> GeneratesTargets,
    IReadOnlyList<OutputFallbackDto> OutputFallbacks,
    IReadOnlyList<DimensionDefinitionDto> Dimensions,
    ArtifactFoundDto? FoundationArtifact = null,
    ArtifactFoundDto? SlotArtifact = null)
    : BlueprintVersionDto(
        Id, VersionTag, Status, Tool, AvailabilityStatus, AvailabilityCheckedAt, AvailabilityMessage, ResolvedDigest,
        IsRunnable, HasDigestMismatch, Description, IsLatestRunnable, CheckRequestedAt, Candidate);

/// <param name="RunsOn">The environment blueprints it is designed against.</param>
public abstract record WorkloadBlueprintVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    BlueprintToolModel Tool,
    BlueprintVersionAvailability AvailabilityStatus,
    DateTimeOffset? AvailabilityCheckedAt,
    string? AvailabilityMessage,
    string? ResolvedDigest,
    bool IsRunnable,
    bool HasDigestMismatch,
    string? Description,
    bool IsLatestRunnable,
    DateTimeOffset? CheckRequestedAt,
    BlueprintCandidateSourceDto? Candidate,
    IReadOnlyList<Guid> RunsOn)
    : BlueprintVersionDto(
        Id, VersionTag, Status, Tool, AvailabilityStatus, AvailabilityCheckedAt, AvailabilityMessage, ResolvedDigest,
        IsRunnable, HasDigestMismatch, Description, IsLatestRunnable, CheckRequestedAt, Candidate);

public sealed record ComponentBlueprintVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    BlueprintToolModel Tool,
    BlueprintVersionAvailability AvailabilityStatus,
    DateTimeOffset? AvailabilityCheckedAt,
    string? AvailabilityMessage,
    string? ResolvedDigest,
    bool IsRunnable,
    bool HasDigestMismatch,
    string? Description,
    bool IsLatestRunnable,
    DateTimeOffset? CheckRequestedAt,
    BlueprintCandidateSourceDto? Candidate,
    IReadOnlyList<Guid> RunsOn)
    : WorkloadBlueprintVersionDto(
        Id, VersionTag, Status, Tool, AvailabilityStatus, AvailabilityCheckedAt, AvailabilityMessage, ResolvedDigest,
        IsRunnable, HasDigestMismatch, Description, IsLatestRunnable, CheckRequestedAt, Candidate, RunsOn);

public sealed record ResourceBlueprintVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    BlueprintToolModel Tool,
    BlueprintVersionAvailability AvailabilityStatus,
    DateTimeOffset? AvailabilityCheckedAt,
    string? AvailabilityMessage,
    string? ResolvedDigest,
    bool IsRunnable,
    bool HasDigestMismatch,
    string? Description,
    bool IsLatestRunnable,
    DateTimeOffset? CheckRequestedAt,
    BlueprintCandidateSourceDto? Candidate,
    IReadOnlyList<Guid> RunsOn)
    : WorkloadBlueprintVersionDto(
        Id, VersionTag, Status, Tool, AvailabilityStatus, AvailabilityCheckedAt, AvailabilityMessage, ResolvedDigest,
        IsRunnable, HasDigestMismatch, Description, IsLatestRunnable, CheckRequestedAt, Candidate, RunsOn);

/// <summary>What a check found of one level's artifact.</summary>
public sealed record ArtifactFoundDto(BlueprintVersionAvailability Availability, string? Message);

public sealed record BlueprintModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    BlueprintType Type,
    BlueprintToolType ToolType,
    BlueprintStatus Status,
    Guid OwnerId,
    string? Description,
    string? DeprecationReason,
    string? ArchiveReason,
    AuditDto Audit);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IBlueprintReadStore
{
    /// <summary>
    /// How many components, resources or environments use each of <paramref name="versionIds"/> as the version in
    /// force. A version that none of them uses has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountSubjectsUsingAsync(IReadOnlyList<Guid> versionIds, CancellationToken ct = default);

    Task<BlueprintModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<BlueprintModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>
    /// The blueprint one of its versions belongs to.
    /// </summary>
    /// <remarks>
    /// For the callers that hold a version and need the blueprint it belongs to. For example, an executor knows which
    /// version a group pinned, and it needs the blueprint's name and type to fetch and render that version. A version
    /// has no artifact path of its own.
    /// </remarks>
    Task<BlueprintModel?> GetByVersionIdAsync(Guid versionId, CancellationToken ct = default);

    Task<PagedResult<BlueprintModel>> ListAsync(ListBlueprintsQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<BlueprintModel>> ListPageAsync(
        ListBlueprintsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves a blueprint per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, BlueprintModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The tags of these versions, whichever blueprint holds them. A placement's pins and a deployment are named by
    /// these tags. Batched, so a field per row costs one query.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> GetVersionTagsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default);

    /// <summary>
    /// One blueprint version by its own id, without knowing which blueprint owns it.
    /// </summary>
    /// <remarks>
    /// A version id is what a spec version and a profile entry both store, so the callers that need
    /// to read a version's schema back have the version and not the blueprint. Looking the parent up
    /// first would be a query to find out which query to run.
    /// </remarks>
    Task<BlueprintVersionDto?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default);

    /// <summary>
    /// The versions of several blueprints at once, keyed by blueprint id. The schema's
    /// <c>latestRunnableVersionTag</c> is a resolver over these rather than a stored column, so a list of
    /// blueprints that does not ask for versions never loads their history.
    /// </summary>
    Task<ILookup<Guid, BlueprintVersionDto>> GetVersionsForBlueprintsAsync(
        IReadOnlyList<Guid> blueprintIds,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetBlueprintByIdQuery(Guid Id) : IQuery<GetBlueprintByIdQuery, BlueprintModel?>;

internal sealed class GetBlueprintByIdQueryHandler(IBlueprintReadStore store)
    : IRequestHandler<GetBlueprintByIdQuery, ValueTask<BlueprintModel?>>
{
    public async ValueTask<BlueprintModel?> Handle(
        GetBlueprintByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetBlueprintByNameQuery(string Name)
    : IQuery<GetBlueprintByNameQuery, BlueprintModel?>;

internal sealed class GetBlueprintByNameQueryHandler(IBlueprintReadStore store)
    : IRequestHandler<GetBlueprintByNameQuery, ValueTask<BlueprintModel?>>
{
    public async ValueTask<BlueprintModel?> Handle(
        GetBlueprintByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

/// <summary>
/// The blueprint one of its versions belongs to.
/// </summary>
/// <remarks>
/// An executor needs this lookup. A group pins a <em>version</em>, and fetching its artifact needs the blueprint's
/// name and type. Asking <c>blueprint(id:)</c> with a version's id is a well-formed request for a blueprint that does
/// not exist, so it answers null.
/// </remarks>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetBlueprintByVersionIdQuery(Guid VersionId)
    : IQuery<GetBlueprintByVersionIdQuery, BlueprintModel?>;

internal sealed class GetBlueprintByVersionIdQueryHandler(IBlueprintReadStore store)
    : IRequestHandler<GetBlueprintByVersionIdQuery, ValueTask<BlueprintModel?>>
{
    public async ValueTask<BlueprintModel?> Handle(
        GetBlueprintByVersionIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByVersionIdAsync(request.VersionId, cancellationToken);
}

[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record ListBlueprintsQuery(
    string? Search = null,
    string? Status = null,
    string? Type = null,
    string? ToolType = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListBlueprintsQuery, PagedResult<BlueprintModel>>;

internal sealed class ListBlueprintsQueryHandler(IBlueprintReadStore store)
    : IRequestHandler<ListBlueprintsQuery, ValueTask<PagedResult<BlueprintModel>>>
{
    public async ValueTask<PagedResult<BlueprintModel>> Handle(
        ListBlueprintsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListBlueprintsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record ListBlueprintsPageQuery(ListBlueprintsQuery Filter, PagingArguments Paging)
    : IQuery<ListBlueprintsPageQuery, Page<BlueprintModel>>;

internal sealed class ListBlueprintsPageQueryHandler(IBlueprintReadStore store)
    : IRequestHandler<ListBlueprintsPageQuery, ValueTask<Page<BlueprintModel>>>
{
    public async ValueTask<Page<BlueprintModel>> Handle(
        ListBlueprintsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>One name an input may read, what it reads, and whether work at every instance can answer it.</summary>
/// <param name="Name">As an author writes it — <c>artifact.tag</c>, <c>environment.outputs.tier</c>.</param>
/// <param name="AlwaysResolvable">
/// False for a name that some work cannot answer, such as <c>spec.version</c> on work started by hand. The resolver
/// then leaves the name out. An editor offers such names one input at a time and never applies them to many inputs
/// at once.
/// </param>
public sealed record VocabularyEntryDto(string Name, string Description, bool AlwaysResolvable);

/// <summary>
/// The names an input of a blueprint type may read at a level. This is the closed vocabulary (ADR014), so an editor's
/// picker offers exactly what the server will accept.
/// </summary>
/// <param name="BlueprintType">A <c>BlueprintType</c>: <c>Component</c>, <c>Resource</c> or <c>Environment</c>.</param>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c>, or <c>Slot</c> for what each slot builds.</param>
/// <param name="VersionId">
/// The version being edited, whose environment contract lists the <c>environment.outputs.*</c> it may read. Without
/// a version, no environment output is offered, because a blueprint reads an environment's outputs only through its
/// contract.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetValueVocabularyQuery(string BlueprintType, string? Level = null, Guid? VersionId = null)
    : IQuery<GetValueVocabularyQuery, IReadOnlyList<VocabularyEntryDto>>;

internal sealed class GetValueVocabularyQueryHandler(IBlueprintReader blueprints)
    : IRequestHandler<GetValueVocabularyQuery, ValueTask<IReadOnlyList<VocabularyEntryDto>>>
{
    public async ValueTask<IReadOnlyList<VocabularyEntryDto>> Handle(
        GetValueVocabularyQuery request,
        CancellationToken cancellationToken)
    {
        var version = request.VersionId is { } versionId
            ? await blueprints.GetVersionByIdAsync(versionId, cancellationToken)
            : null;

        var type = RequestMapping.ToEnum<BlueprintType>(request.BlueprintType, "blueprint type");

        var contract = version is null
            ? null
            : await EnvironmentContractResolver.ForAsync(blueprints, version, cancellationToken);

        var names = ValueVocabulary.For(type, BlueprintDrafts.ToLevel(request.Level), contract);

        return [.. names.Select(name => new VocabularyEntryDto(name.Name, name.Description, name.AlwaysResolvable))];
    }
}

/// <summary>
/// The names an environment blueprint version's target generation may read at a level, each with what it reads. A
/// form then offers exactly what the server accepts (ADR011).
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c>, or <c>Slot</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetTargetGenerationVocabularyQuery(Guid VersionId, string Level)
    : IQuery<GetTargetGenerationVocabularyQuery, IReadOnlyList<VocabularyEntryDto>>;

internal sealed class GetTargetGenerationVocabularyQueryHandler(IBlueprintReader blueprints)
    : IRequestHandler<GetTargetGenerationVocabularyQuery, ValueTask<IReadOnlyList<VocabularyEntryDto>>>
{
    public async ValueTask<IReadOnlyList<VocabularyEntryDto>> Handle(
        GetTargetGenerationVocabularyQuery request,
        CancellationToken cancellationToken)
    {
        var version = await blueprints.GetVersionByIdAsync(request.VersionId, cancellationToken)
                      ?? throw new NotFoundException("Blueprint Version", request.VersionId);

        if (version is not EnvironmentBlueprintVersion environment)
        {
            throw new OrchestratorDomainException(
                "Only an environment blueprint's version generates targets, and this one is a workload's.");
        }

        var level = RequestMapping.ToEnum<EnvironmentLevel>(request.Level, "level");

        return [.. ValueVocabulary.ForTargetGeneration(environment, level)
            .Select(name => new VocabularyEntryDto(name.Name, name.Description, name.AlwaysResolvable))];
    }
}

// ── Tool releases ──

/// <summary>One release of a standard tool, as its publisher lists it.</summary>
/// <param name="Version">Without a leading <c>v</c>, which is how a blueprint version pins it.</param>
public sealed record ToolReleaseModel(string Version);

/// <summary>
/// The releases a standard tool's publisher lists — what a version pin may name.
/// </summary>
/// <remarks>
/// A port onto another party's index: HashiCorp's release index for Terraform, and Helm's GitHub releases. The
/// Orchestrator checks nothing about a pin, so a version that was never released fails with a 404 at the first tool
/// step. Offering only what exists is the closest thing to validation there is. This lives here rather than in the
/// Portal so that a CLI offers the same list.
/// </remarks>
public interface IToolReleaseCatalog
{
    /// <summary>Stable releases, newest first. Empty for a tool with no public index.</summary>
    Task<IReadOnlyList<ToolReleaseModel>> ListAsync(BlueprintToolType tool, CancellationToken ct = default);
}

/// <summary>
/// A publisher's index could not be read. The message says which index and what it answered, because the form shows
/// it beside a field where the author then types the version.
/// </summary>
public sealed class ToolReleaseIndexUnavailableException(string message, Exception? inner = null)
    : OrchestratorDomainException(message, inner!);

/// <summary>The releases a standard tool's publisher lists, newest first.</summary>
/// <param name="Tool">A <c>BlueprintToolType</c>, such as <c>Terraform</c> or <c>Helm</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record ListToolReleasesQuery(string Tool)
    : IQuery<ListToolReleasesQuery, IReadOnlyList<ToolReleaseModel>>;

internal sealed class ListToolReleasesQueryHandler(IToolReleaseCatalog catalog)
    : IRequestHandler<ListToolReleasesQuery, ValueTask<IReadOnlyList<ToolReleaseModel>>>
{
    public async ValueTask<IReadOnlyList<ToolReleaseModel>> Handle(
        ListToolReleasesQuery request,
        CancellationToken cancellationToken)
    {
        var tool = RequestMapping.ToEnum<BlueprintToolType>(request.Tool, "tool");

        return await catalog.ListAsync(tool, cancellationToken);
    }
}
