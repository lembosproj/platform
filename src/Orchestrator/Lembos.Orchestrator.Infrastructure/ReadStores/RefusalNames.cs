using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores;

/// <summary>
/// Names for an ownership refusal. It names the types a guard is handed by reference: a spec's or an instance's
/// subject, and an environment instance's environment.
/// </summary>
internal sealed class RefusalNames(OrchestratorDbContext context) : IRefusalNames
{
    public async ValueTask<string?> PrincipalAsync(Guid principalId, CancellationToken cancellationToken = default) =>
        await context.Principals.AsNoTracking()
            .Where(principal => principal.Id == principalId)
            .Select(principal => principal.Name)
            .FirstOrDefaultAsync(cancellationToken);

    public async ValueTask<string?> EntityAsync(EntityRef reference, CancellationToken cancellationToken = default) =>
        reference.Type switch
        {
            CatalogEntityTypes.Component => await context.Components.AsNoTracking()
                .Where(component => component.Id == reference.Id)
                .Select(component => component.Name.Namespace + "/" + component.Name.Name)
                .FirstOrDefaultAsync(cancellationToken),
            CatalogEntityTypes.Resource => await context.Resources.AsNoTracking()
                .Where(resource => resource.Id == reference.Id)
                .Select(resource => resource.Name.Namespace + "/" + resource.Name.Name)
                .FirstOrDefaultAsync(cancellationToken),
            DeliveryEntityTypes.Environment => await context.Environments.AsNoTracking()
                .Where(environment => environment.Id == reference.Id)
                .Select(environment => environment.Name.Namespace + "/" + environment.Name.Name)
                .FirstOrDefaultAsync(cancellationToken),
            _ => null
        };
}
