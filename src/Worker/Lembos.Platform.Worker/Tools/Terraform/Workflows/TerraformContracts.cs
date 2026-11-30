using System.Text.Json.Serialization;
using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Terraform.Workflows;

/// <summary>
/// Everything a module's half of an instance step group needs, assembled by preparation: the module, the accounts, and
/// where its state lives. Every module tool shares it, and a record per tool derived from it says which binary applies
/// it.
/// </summary>
/// <remarks>
/// Assembled by one activity rather than several, because the parts constrain each other. The group chooses the module,
/// the environment chooses the account, and both decide the state key. If the parts were read separately, a workflow
/// could interleave them with a change and act on a combination that never existed.
/// </remarks>
/// <param name="Destroy">
/// Whether this work tears its level down rather than building it. It is planned with <c>-destroy</c> against the same
/// state key, and applied the same way.
/// </param>
/// <param name="Providers">
/// A target for every provider configuration the module needs, as the group's first step resolved them, so its plan and
/// its apply reach the same accounts in the same regions (ADR011). It is empty for a module that was never read. Such a
/// module is given its target's account as its provider, as before modules were read.
/// </param>
/// <param name="TargetId">
/// The target the work runs against: the account its state is kept in, or else its module's first target. It is null
/// for a module that reaches nothing and whose state the platform keeps. Such work opens no session at all.
/// </param>
/// <param name="Connection">
/// Where <paramref name="TargetId"/> is, which is where the backend and a module that was never read are pointed.
/// </param>
/// <param name="State">Where the work keeps its state, as the group's first step resolved it (ADR012).</param>
/// <param name="Mark">
/// What every AWS resource the module makes is tagged with, through its provider's <c>default_tags</c> (ADR005). It is
/// null for work that was asked for before the marks existed.
/// </param>
/// <param name="DriftIgnores">
/// The attributes in the module's resources that a drift check does not count, as its blueprint version says (ADR005).
/// Null means none.
/// </param>
/// <param name="Imports">
/// What a person adopted for this attempt: each is an <c>import</c> block of the root module, so the plan shows it and
/// the apply brings it under the state (ADR012). Null means none.
/// </param>
/// <param name="ToolVersion">
/// The build of the tool that applies it, as its blueprint version pins it, or else the fleet's default build.
/// </param>
public abstract record ModuleWorkContext(
    ToolWork Work,
    string BlueprintName,
    string ToolVersion,
    Guid? TargetId,
    ArtifactCoordinate Artifact,
    TargetConnection? Connection,
    StateBackend State,
    IReadOnlyList<string> OutputNames,
    string VariablesJson,
    bool IsPreview,
    bool Destroy = false,
    IReadOnlyList<ToolProvider>? Providers = null,
    InstanceMark? Mark = null,
    IReadOnlyList<ResourceDriftIgnore>? DriftIgnores = null,
    IReadOnlyList<ModuleImport>? Imports = null) : ToolWorkContext(Work, IsPreview, Destroy)
{
    /// <summary>Both module tools are run by one fleet, which fetches the binary the work names.</summary>
    public override string TaskQueue => PlatformWorkflows.ModuleExecutionQueue;
}

/// <summary>A module's work applied with Terraform.</summary>
public sealed record TerraformWorkContext(
    ToolWork Work,
    string BlueprintName,
    string ToolVersion,
    Guid? TargetId,
    ArtifactCoordinate Artifact,
    TargetConnection? Connection,
    StateBackend State,
    IReadOnlyList<string> OutputNames,
    string VariablesJson,
    bool IsPreview,
    bool Destroy = false,
    IReadOnlyList<ToolProvider>? Providers = null,
    InstanceMark? Mark = null,
    IReadOnlyList<ResourceDriftIgnore>? DriftIgnores = null,
    IReadOnlyList<ModuleImport>? Imports = null)
    : ModuleWorkContext(
        Work, BlueprintName, ToolVersion, TargetId, Artifact, Connection, State, OutputNames, VariablesJson, IsPreview,
        Destroy, Providers, Mark, DriftIgnores, Imports)
{
    internal override BlueprintToolType ToolType => BlueprintToolType.Terraform;
}

/// <summary>A module's work applied with OpenTofu.</summary>
public sealed record OpenTofuWorkContext(
    ToolWork Work,
    string BlueprintName,
    string ToolVersion,
    Guid? TargetId,
    ArtifactCoordinate Artifact,
    TargetConnection? Connection,
    StateBackend State,
    IReadOnlyList<string> OutputNames,
    string VariablesJson,
    bool IsPreview,
    bool Destroy = false,
    IReadOnlyList<ToolProvider>? Providers = null,
    InstanceMark? Mark = null,
    IReadOnlyList<ResourceDriftIgnore>? DriftIgnores = null,
    IReadOnlyList<ModuleImport>? Imports = null)
    : ModuleWorkContext(
        Work, BlueprintName, ToolVersion, TargetId, Artifact, Connection, State, OutputNames, VariablesJson, IsPreview,
        Destroy, Providers, Mark, DriftIgnores, Imports)
{
    internal override BlueprintToolType ToolType => BlueprintToolType.OpenTofu;
}

/// <summary>
/// The attributes that a module's drift check does not count, in every resource of one type or in one resource, as its
/// blueprint version says.
/// </summary>
/// <param name="Address">
/// One resource of <paramref name="Type"/>, by its address. A step written without its key covers each key of it. When
/// it is null, the rule covers every resource of the type.
/// </param>
/// <param name="Attributes">
/// Each attribute as <c>ignore_changes</c> names it, such as <c>desired_capacity</c> or <c>tags_all["team"]</c>.
/// </param>
public sealed record ResourceDriftIgnore(string Type, string? Address, IReadOnlyList<string> Attributes)
{
    /// <summary>Whether it is about the resource of <paramref name="type"/> at <paramref name="address"/>.</summary>
    public bool Covers(string type, string address)
    {
        if (!string.Equals(Type, type, StringComparison.Ordinal))
            return false;

        if (Address is null)
            return true;

        var (rule, found) = (Steps(Address), Steps(address));

        return rule.Count == found.Count
               && rule.Zip(found).All(pair => pair.First.Name == pair.Second.Name
                                              && (pair.First.Key is null || pair.First.Key == pair.Second.Key));
    }

    /// <summary>What it is about, as a report names it: <c>every aws_autoscaling_group</c>, or the address.</summary>
    public string Said => Address ?? $"every {Type}";

    /// <summary>
    /// An address's steps, each a name and the key written after it: <c>module.app[0].aws_s3_bucket.logs</c> is
    /// <c>module</c>, <c>app[0]</c>, <c>aws_s3_bucket</c>, <c>logs</c>. A '.' inside a key does not end a step.
    /// </summary>
    private static List<(string Name, string? Key)> Steps(string address)
    {
        List<(string, string?)> steps = [];
        var (start, depth, quoted) = (0, 0, false);

        for (var at = 0; at <= address.Length; at++)
        {
            var character = at < address.Length ? address[at] : '.';

            if (quoted)
            {
                if (character == '\\')
                    at++;
                else if (character == '"')
                    quoted = false;

                continue;
            }

            switch (character)
            {
                case '"':
                    quoted = true;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    break;
                case '.' when depth == 0:
                    var step = address[start..at];
                    var bracket = step.IndexOf('[', StringComparison.Ordinal);
                    steps.Add(bracket < 0 ? (step, null) : (step[..bracket], step[bracket..]));
                    start = at + 1;
                    break;
            }
        }

        return steps;
    }
}

/// <summary>
/// One provider configuration that the module is given: its local name and alias as the module writes them, the target
/// a session is opened on for it, and the region its provider is pinned to, when it takes one.
/// </summary>
public sealed record ToolProvider(string LocalName, string? Alias, Guid TargetId, string? Region)
{
    /// <summary>The name a module's providers map uses for it, such as <c>aws.network</c>.</summary>
    public override string ToString() => Alias is null ? LocalName : $"{LocalName}.{Alias}";
}

/// <summary>
/// Where the work keeps its state, one record per backend, as the group's first step resolved it (ADR012).
/// </summary>
/// <remarks>
/// Polymorphic on the wire because it crosses the workflow. Each backend's settings arrive as that backend's record,
/// and a backend added later is a new record here rather than another nullable field.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "backend")]
[JsonDerivedType(typeof(PlatformStateBackend), "platform")]
[JsonDerivedType(typeof(S3StateBackend), "s3")]
[JsonDerivedType(typeof(KubernetesStateBackend), "kubernetes")]
[JsonDerivedType(typeof(AzureRmStateBackend), "azurerm")]
[JsonDerivedType(typeof(GcsStateBackend), "gcs")]
public abstract record StateBackend;

/// <summary>Kept by the platform, over the tool's <c>http</c> backend, at the instance's address.</summary>
public sealed record PlatformStateBackend(string Address) : StateBackend;

/// <summary>In a bucket of the target's account, under the instance's address.</summary>
public sealed record S3StateBackend(string BucketName, string Region, string Key, S3StateLock Lock) : StateBackend;

/// <summary>How S3 state is locked.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "lock")]
[JsonDerivedType(typeof(DynamoTableStateLock), "table")]
[JsonDerivedType(typeof(LockfileStateLock), "lockfile")]
public abstract record S3StateLock;

public sealed record DynamoTableStateLock(string Table) : S3StateLock;

public sealed record LockfileStateLock : S3StateLock;

/// <summary>In a Secret of the target's cluster, named for the instance's address.</summary>
/// <param name="SecretSuffix">
/// What the Secret and its Lease are named for: a digest of the address, as short as a label allows.
/// </param>
public sealed record KubernetesStateBackend(string SecretSuffix, string Namespace) : StateBackend;

/// <summary>
/// In a blob of the target's subscription's state storage, under the instance's address, locked by a lease on the blob.
/// </summary>
/// <remarks>Every name is given: the subscription's own, or the platform's when the subscription named none.</remarks>
/// <param name="Cloud">As <c>azurerm</c> writes it — <c>public</c>, <c>usgovernment</c>, <c>china</c>.</param>
public sealed record AzureRmStateBackend(
    string SubscriptionId,
    string Cloud,
    string ResourceGroup,
    string StorageAccount,
    string Container,
    string Location,
    string Key) : StateBackend
{
    internal AzureStateStore Store => new(SubscriptionId, ResourceGroup, StorageAccount, Container, Location);
}

/// <summary>
/// In an object of the target's project's state bucket, under the instance's address, locked by a lock object beside
/// it.
/// </summary>
/// <remarks>Every name is given: the project's own bucket, or the platform's when the project named none.</remarks>
/// <param name="Prefix">Where in the bucket the state sits: the level's prefix, then the instance's address.</param>
/// <param name="EmulatorUrl">An emulator used in place of Google. The backend is pointed at its storage.</param>
public sealed record GcsStateBackend(
    string ProjectId,
    string UniverseDomain,
    string? EmulatorUrl,
    string BucketName,
    string Location,
    string Prefix) : StateBackend
{
    internal GcsStateBucket Bucket => new(ProjectId, BucketName, Location, UniverseDomain, EmulatorUrl);
}

/// <summary>A resource a module's work imports into its state where it already stands (ADR012).</summary>
/// <param name="Address">Its address in the root module, as Terraform named it when it found the resource.</param>
/// <param name="Id">The ID its provider imports it by.</param>
/// <param name="Replace">
/// Whether the plan also replaces it (<c>-replace</c>). False by default, so a workflow started before it existed replays.
/// </param>
public sealed record ModuleImport(string Address, string Id, bool Replace = false);
