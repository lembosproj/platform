using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;

public interface IBusinessDomainRepository : IRepository<BusinessDomain>
{
    BusinessDomain Add(BusinessDomain entity);
    void Update(BusinessDomain entity);
    Task<BusinessDomain?> GetAsync(Guid id, CancellationToken ct = default);
    Task<BusinessDomain?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>
    /// The ancestor chain of <paramref name="domainId"/>, including itself, nearest first. It is for the cycle check
    /// in <see cref="BusinessDomain.ChangeParent"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid domainId, CancellationToken ct = default);

    /// <summary>Whether any domain names <paramref name="domainId"/> as its parent.</summary>
    Task<bool> HasChildDomainsAsync(Guid domainId, CancellationToken ct = default);
}
