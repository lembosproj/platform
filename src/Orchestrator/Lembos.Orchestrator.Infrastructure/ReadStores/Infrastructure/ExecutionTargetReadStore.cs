using GreenDonut.Data;
using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;

internal sealed class ExecutionTargetReadStore(OrchestratorDbContext context) : IExecutionTargetReadStore
{
    public async Task<ExecutionTargetModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(target => target.Id == id, ct));

    public async Task<ExecutionTargetModel?> GetByNameAsync(
        QualifiedName name,
        CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            target => target.Name.Namespace == name.Namespace && target.Name.Name == name.Name, ct));

    public async Task<IReadOnlyList<ExecutionTargetModel>> ListGeneratedForEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default) =>
        [
            .. (await Detailed()
                    .Where(target => target.Generated!.EnvironmentId == environmentId)
                    .OrderBy(target => target.Generated!.SlotName)
                    .ThenBy(target => target.Type)
                    .ToListAsync(ct))
                .Select(target => Map(target)!)
        ];

    public async Task<IReadOnlyDictionary<Guid, ExecutionTargetModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var targets = await Detailed().Where(target => ids.Contains(target.Id)).ToListAsync(ct);
        return targets.ToDictionary(target => target.Id, target => Map(target)!);
    }

    public async Task<PagedResult<ExecutionTargetModel>> ListAsync(
        ListExecutionTargetsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var rows = await source.Skip(skip).Take(pageSize).ToListAsync(ct);
        var items = rows.Select(target => MapIfCapable(target, query)).OfType<ExecutionTargetModel>().ToList();

        return new PagedResult<ExecutionTargetModel>(items, page, pageSize, total);
    }

    public async Task<Page<ExecutionTargetModel>> ListPageAsync(
        ListExecutionTargetsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, target => MapIfCapable(target, filter));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<ExecutionTarget> Listed(ListExecutionTargetsQuery query)
    {
        var source = context.ExecutionTargets.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(target =>
                target.Name.Name.Contains(term) ||
                target.Name.Namespace.Contains(term) ||
                (target.Description != null && target.Description.Contains(term)));
        }

        if (Enum.TryParse<ExecutionTargetStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(target => target.Status == status);
        // Provider is derived from Type rather than stored, so filtering by it filters by the types
        // that yield it — which keeps the filter honest without a column that could disagree.
        if (!string.IsNullOrWhiteSpace(query.Provider))
        {
            var types = Enum.GetValues<ExecutionTargetType>()
                .Where(candidate => string.Equals(
                    ExecutionTargetTypeRules.Of(candidate).Provider, query.Provider, StringComparison.OrdinalIgnoreCase))
                .ToList();

            source = source.Where(target => types.Contains(target.Type));
        }

        if (Enum.TryParse<ExecutionTargetType>(query.Type, ignoreCase: true, out var targetType))
            source = source.Where(target => target.Type == targetType);

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(target => owners.Contains(target.OwnerId));
        if (query.ParentId is { } parentId)
        {
            var parentRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, parentId);
            source = source.Where(target => target.Generated!.Parent == parentRef);
        }
        if (query.CredentialId is { } credentialId)
            source = source.Where(target => target.Registered!.CredentialId == credentialId);

        return source
            .Include(target => target.CreatedBy)
            .Include(target => target.LastModifiedBy)
            .OrderBy(target => target.Name.Namespace).ThenBy(target => target.Name.Name).ThenBy(target => target.Id);
    }

    /// <summary>The target's model, or null when it lacks the capability the query asks for.</summary>
    /// <remarks>
    /// Capabilities are a converted JSON column, so a capability filter cannot be translated to SQL. Applied after
    /// materialisation, and only to the page — filtering before paging would need the whole table in memory, which is
    /// worse than a slightly imprecise page count.
    /// </remarks>
    private static ExecutionTargetModel? MapIfCapable(ExecutionTarget target, ListExecutionTargetsQuery query) =>
        string.IsNullOrWhiteSpace(query.Capability) || target.HasCapability(query.Capability) ? Map(target) : null;

    private IQueryable<ExecutionTarget> Detailed() =>
        context.ExecutionTargets.AsNoTracking()
            .Include(target => target.CreatedBy)
            .Include(target => target.LastModifiedBy);

    private static ExecutionTargetModel? Map(ExecutionTarget? target)
    {
        if (target is null)
            return null;

        var (id, name, provider, type, status, method) =
            (target.Id, target.Name, target.Provider, target.Type, target.Status, target.Method);
        var (emulator, origin, audit) = (target.Connection.EmulatorUrl, Map(target.Origin), ReadStoreMapping.ToAudit(target));
        List<string> capabilities = [.. target.Capabilities];

        return target switch
        {
            AwsAccountTarget aws => new AwsAccountTargetModel(
                id, name.Namespace, name.Name, name.ToString(), provider, type, status, target.IsAcceptingWork, method,
                emulator, origin, target.VerificationStatus, target.VerifiedAt, target.VerificationMessage,
                target.Description, capabilities, target.OwnerId, audit, target.CheckRequestedAt,
                aws.Connection.AccountId, aws.Connection.Partition, aws.Connection.UsePathStyle,
                aws.StateBucket is { } bucket ? new StateBucketModel(bucket.BucketName, bucket.Region) : null),
            AzureSubscriptionTarget azure => new AzureSubscriptionTargetModel(
                id, name.Namespace, name.Name, name.ToString(), provider, type, status, target.IsAcceptingWork, method,
                emulator, origin, target.VerificationStatus, target.VerifiedAt, target.VerificationMessage,
                target.Description, capabilities, target.OwnerId, audit, target.CheckRequestedAt,
                azure.Connection.SubscriptionId, azure.Connection.Cloud,
                azure.StateStorage is { } storage
                    ? new AzureStateStorageModel(storage.Location, storage.ResourceGroup, storage.StorageAccount, storage.Container)
                    : null),
            GcpProjectTarget gcp => new GcpProjectTargetModel(
                id, name.Namespace, name.Name, name.ToString(), provider, type, status, target.IsAcceptingWork, method,
                emulator, origin, target.VerificationStatus, target.VerifiedAt, target.VerificationMessage,
                target.Description, capabilities, target.OwnerId, audit, target.CheckRequestedAt,
                gcp.Connection.ProjectId, gcp.Connection.UniverseDomain,
                gcp.StateBucket is { } bucket ? new GcsStateBucketModel(bucket.Location, bucket.BucketName) : null),
            KubernetesClusterTarget cluster => new KubernetesClusterTargetModel(
                id, name.Namespace, name.Name, name.ToString(), provider, type, status, target.IsAcceptingWork, method,
                emulator, origin, target.VerificationStatus, target.VerifiedAt, target.VerificationMessage,
                target.Description, capabilities, target.OwnerId, audit, target.CheckRequestedAt,
                cluster.Connection.ServerUrl, cluster.Connection.CertificateAuthority, cluster.Connection.Namespace,
                cluster.Connection.Eks is { } eks ? new EksClusterModel(eks.ClusterName, eks.Region) : null,
                cluster.Connection.Aks is { } aks ? new AksClusterModel(aks.ClusterName, aks.ResourceGroup) : null),
            CloudflareAccountTarget cloudflare => new CloudflareAccountTargetModel(
                id, name.Namespace, name.Name, name.ToString(), provider, type, status, target.IsAcceptingWork, method,
                emulator, origin, target.VerificationStatus, target.VerifiedAt, target.VerificationMessage,
                target.Description, capabilities, target.OwnerId, audit, target.CheckRequestedAt,
                cloudflare.Connection.AccountId),
            _ => throw new InvalidOperationException($"No read model for {Article.Before(target.GetType().Name)}.")
        };
    }

    private static TargetOriginModel Map(TargetOrigin origin) => origin switch
    {
        RegisteredOrigin registered => new RegisteredOriginModel(registered.CredentialId),
        GeneratedOrigin generated => new GeneratedOriginModel(
            generated.Parent.Id, generated.GeneratedBy.Type, generated.GeneratedBy.Id, generated.EnvironmentId,
            generated.SlotName),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(origin.GetType().Name)}.")
    };
}
