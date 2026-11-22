using Lembos.Orchestrator.Application.Catalog.BusinessDomains;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

/// <remarks>
/// Serves both the software system's <c>businessDomain</c> and a domain's own <c>parent</c>. Without the batch, a
/// page of domains rendered as a tree would walk up one row at a time.
/// </remarks>
internal static class BusinessDomainDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, BusinessDomainModel>> GetBusinessDomainByIdAsync(
        IReadOnlyList<Guid> keys,
        IBusinessDomainReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
