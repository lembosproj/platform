using System.Security.Cryptography;
using System.Text;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Works out what a module tool works from, out of what an instance step group resolved of its context: where the work
/// keeps its state, at which address, and the target each provider configuration was given (ADR011, ADR012). Every
/// module tool shares it. A preparer per tool, derived from it, says which build applies the work and which record
/// carries it.
/// </summary>
internal abstract class ModulePreparer : IToolPreparer
{
    public abstract BlueprintToolType ToolType { get; }

    /// <summary>The build that applies the work when the blueprint version pins none.</summary>
    protected abstract string DefaultVersion { get; }

    /// <summary>The work, in this tool's record.</summary>
    protected abstract ModuleWorkContext Context(
        ToolWork work,
        string blueprintName,
        string toolVersion,
        Guid? targetId,
        ArtifactCoordinate artifact,
        TargetConnection? connection,
        StateBackend state,
        IReadOnlyList<string> outputNames,
        string variablesJson,
        bool isPreview,
        bool destroy,
        IReadOnlyList<ToolProvider> providers,
        InstanceMark? mark,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores,
        IReadOnlyList<ModuleImport>? imports);

    public ToolPreparationReport Prepare(ToolPreparationContext work)
    {
        var (request, target) = (work.Request, work.Target);

        if (request.ToolContext is not IModuleContextFields context)
            return ToolPreparationReport.Refused("Nothing records what its module works from. Ask for it again.");

        var connection = target is null
            ? null
            : new TargetConnection(
                target.EmulatorUrl, target.EmulatorUrl is not null,
                work.Region ?? AwsClients.CommercialRegion);

        if ((AzureRefusal(context.State, target) ?? AzureVersionRefusal(context.State, ToolType, work.ToolVersion ?? DefaultVersion)
                ?? GcsRefusal(context.State, target))
            is { } refusal)
        {
            return ToolPreparationReport.Refused(refusal);
        }

        if (StateOf(context, target, connection) is not { } state)
        {
            return ToolPreparationReport.Refused(
                "It keeps its state in a target it does not reach. Ask for it again: what it works against is resolved "
                + "before it runs.");
        }

        return ToolPreparationReport.Prepared(Context(
            request.Work,
            work.BlueprintName,
            work.ToolVersion ?? DefaultVersion,
            target?.Id,
            work.Source,
            connection,
            state,
            work.OutputNames,
            work.ValuesJson,
            request.IsPreview,
            request.Destroy,
            [
                .. context.Providers.Select(provider =>
                    new ToolProvider(provider.LocalName, provider.Alias, provider.TargetId, provider.Region))
            ],
            request.Mark,
            work.Tool is IModuleToolDriftFields module
                ? [.. module.DriftIgnores.Select(ignore => new ResourceDriftIgnore(ignore.Type, ignore.Address, ignore.Attributes))]
                : null,
            request.Imports));
    }

    /// <summary>
    /// Where the work keeps its state, at the address the Orchestrator resolved: with the platform, in its account's
    /// bucket, in its cluster, in its subscription's storage or in its project's bucket. It is null when the work keeps
    /// its state in a target that it does not reach.
    /// </summary>
    /// <remarks>
    /// The address is the Orchestrator's, one per subject at its level in its slot. So every backend keeps a subject's
    /// state under one name, and the platform's own store and a bucket agree on it.
    /// </remarks>
    private static StateBackend? StateOf(
        IModuleContextFields context,
        IGetExecutionTargetForToolWork_ExecutionTarget? target,
        TargetConnection? connection) =>
        context.State switch
        {
            // A registered account's bucket; a target keeping no bucket of its own is named for itself.
            IS3StateFields s3 when target is not null && connection is not null => new S3StateBackend(
                (target as IToolWorkStateBucketFields)?.StateBucket?.BucketName ?? $"lembos-tfstate-{target.QualifiedName.Replace('/', '-')}",
                (target as IToolWorkStateBucketFields)?.StateBucket?.Region ?? connection.Region,
                s3.Prefix is { } prefix ? $"{prefix}/{context.StateAddress}.tfstate" : $"{context.StateAddress}.tfstate",
                s3.Lock is IDynamoTableLockFields table
                    ? new DynamoTableStateLock(table.Table)
                    : new LockfileStateLock()),
            IKubernetesStateFields kubernetes when target is not null => new KubernetesStateBackend(
                // A Secret's name and its label take at most 63 characters, and an address is longer: a digest of it is
                // one name per address.
                $"lembos-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(context.StateAddress)))[..24]}",
                kubernetes.Namespace ?? ClusterNamespace(target) ?? "default"),
            IAzureRmStateFields azure when target is IAzureConnectionFields { StateStorage: { } storage } subscription =>
                AzureRmState(context.StateAddress, azure.Prefix, subscription.SubscriptionId, subscription.Cloud, storage),
            IGcsStateFields gcs when target is IGcpConnectionFields { GcsStateBucket: { } bucket } project =>
                GcsState(context.StateAddress, gcs.Prefix, project.ProjectId, project.UniverseDomain, target.EmulatorUrl,
                    bucket.Location, bucket.BucketName),
            { Type: TerraformStateType.Platform } => new PlatformStateBackend(context.StateAddress),
            _ => null
        };

    /// <summary>
    /// State in Azure, with every name given: the subscription's own, or the platform's when the subscription named
    /// none (<see cref="AzureStateStore"/>).
    /// </summary>
    internal static AzureRmStateBackend AzureRmState(
        string stateAddress, string? prefix, string subscriptionId, AzureCloud cloud, IToolWorkStateStorageFields storage)
    {
        var store = AzureStateStore.Of(
            subscriptionId, storage.Location, storage.ResourceGroup, storage.StorageAccount, storage.Container);

        return new AzureRmStateBackend(
            store.SubscriptionId,
            Lembos.Core.Infrastructure.AzureClouds.Token(Enum.Parse<Lembos.Core.Infrastructure.AzureCloud>(cloud.ToString())),
            store.ResourceGroup,
            store.StorageAccount,
            store.Container,
            store.Location,
            prefix is null ? $"{stateAddress}.tfstate" : $"{prefix}/{stateAddress}.tfstate");
    }

    /// <summary>
    /// The first release whose <c>azurerm</c> backend takes a secret by its file and turns the Azure CLI off: 1.11, in
    /// Terraform and in OpenTofu alike. An earlier one refuses the settings at <c>init</c>.
    /// </summary>
    private static readonly Version AzureRmBackendFrom = new(1, 11);

    /// <summary>Why state in Azure cannot be kept with the version the work runs, or null when it can.</summary>
    internal static string? AzureVersionRefusal(ITerraformStateFields state, BlueprintToolType tool, string version) =>
        state is IAzureRmStateFields
        && Version.TryParse(version.Split('-', '+')[0], out var release)
        && release < AzureRmBackendFrom
            ? $"It keeps its state in Azure, which {tool} reads as the platform signs in only from 1.11, and its blueprint "
              + $"pins {version}. Pin {tool} 1.11 or later."
            : null;

    /// <summary>
    /// Why state in Azure cannot be kept where the work runs, given before the work runs. It is null when it can, or
    /// when the work keeps its state elsewhere.
    /// </summary>
    /// <remarks>
    /// An emulator serves every account's blobs at its own address, but the <c>azurerm</c> backend reaches a blob only
    /// at <c>{account}.blob.{suffix}</c>, which would be Azure itself. So state there is refused, as <c>azuread</c> is.
    /// </remarks>
    internal static string? AzureRefusal(ITerraformStateFields state, IGetExecutionTargetForToolWork_ExecutionTarget? target) =>
        (state, target) switch
        {
            (IAzureRmStateFields, IAzureConnectionFields { StateStorage: null }) =>
                $"It keeps its state in Azure, and subscription {target.QualifiedName} says no location for its state "
                + "storage. Name one on the subscription, then ask for it again.",
            (IAzureRmStateFields, IAzureConnectionFields) when target.EmulatorUrl is not null =>
                $"It keeps its state in Azure, and {target.QualifiedName} is an emulator standing in for Azure, whose "
                + "blobs the azurerm backend cannot reach. Keep its state with Lembos while it runs against the emulator.",
            _ => null
        };

    /// <summary>
    /// State in Cloud Storage, with the bucket named: the project's own, or the platform's when the project named none
    /// (<see cref="GcsStateBucket"/>). The level's prefix, then its address, is where its state sits in the bucket.
    /// </summary>
    internal static GcsStateBackend GcsState(
        string stateAddress,
        string? prefix,
        string projectId,
        string universeDomain,
        string? emulatorUrl,
        string location,
        string? bucketName)
    {
        var bucket = GcsStateBucket.Of(projectId, location, bucketName, universeDomain, emulatorUrl);

        return new GcsStateBackend(
            projectId, universeDomain, emulatorUrl, bucket.BucketName, location,
            prefix is { } within ? $"{within}/{stateAddress}" : stateAddress);
    }

    /// <summary>
    /// Why state in Cloud Storage cannot be kept where the work runs, given before it runs, or null when it can.
    /// </summary>
    internal static string? GcsRefusal(ITerraformStateFields state, IGetExecutionTargetForToolWork_ExecutionTarget? target) =>
        (state, target) is (IGcsStateFields, IGcpConnectionFields { GcsStateBucket: null })
            ? $"It keeps its state in Cloud Storage, and project {target.QualifiedName} says no location for its state "
              + "bucket. Name one on the project, then ask for it again."
            : null;

    /// <summary>
    /// The namespace that a cluster target covers, when it is one namespace rather than the whole cluster.
    /// </summary>
    private static string? ClusterNamespace(ITargetConnectionFields target) =>
        (target as IClusterConnectionFields)?.ClusterNamespace;
}

/// <summary>What Terraform works from.</summary>
internal sealed class TerraformPreparer(ToolchainConfig toolchain) : ModulePreparer
{
    public override BlueprintToolType ToolType => BlueprintToolType.Terraform;

    protected override string DefaultVersion => toolchain.TerraformVersion;

    protected override ModuleWorkContext Context(
        ToolWork work, string blueprintName, string toolVersion, Guid? targetId, ArtifactCoordinate artifact,
        TargetConnection? connection, StateBackend state, IReadOnlyList<string> outputNames, string variablesJson,
        bool isPreview, bool destroy, IReadOnlyList<ToolProvider> providers, InstanceMark? mark,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores, IReadOnlyList<ModuleImport>? imports) =>
        new TerraformWorkContext(work, blueprintName, toolVersion, targetId, artifact, connection, state, outputNames,
            variablesJson, isPreview, destroy, providers, mark, driftIgnores, imports);
}

/// <summary>What OpenTofu works from.</summary>
internal sealed class OpenTofuPreparer(ToolchainConfig toolchain) : ModulePreparer
{
    public override BlueprintToolType ToolType => BlueprintToolType.OpenTofu;

    protected override string DefaultVersion => toolchain.OpenTofuVersion;

    protected override ModuleWorkContext Context(
        ToolWork work, string blueprintName, string toolVersion, Guid? targetId, ArtifactCoordinate artifact,
        TargetConnection? connection, StateBackend state, IReadOnlyList<string> outputNames, string variablesJson,
        bool isPreview, bool destroy, IReadOnlyList<ToolProvider> providers, InstanceMark? mark,
        IReadOnlyList<ResourceDriftIgnore>? driftIgnores, IReadOnlyList<ModuleImport>? imports) =>
        new OpenTofuWorkContext(work, blueprintName, toolVersion, targetId, artifact, connection, state, outputNames,
            variablesJson, isPreview, destroy, providers, mark, driftIgnores, imports);
}
