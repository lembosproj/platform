using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Docs;

internal static class DocumentationSubjectNameReader
{
    /// <summary>Each entity's qualified name, by its id, read from the table of its type.</summary>
    public static async Task<Dictionary<Guid, string>> OfAsync(
        OrchestratorDbContext context, IReadOnlyList<(string Type, Guid Id)> subjects, CancellationToken ct)
    {
        Dictionary<Guid, string> names = [];

        foreach (var type in subjects.Select(subject => subject.Type).Distinct())
        {
            var ids = subjects.Where(subject => subject.Type == type).Select(subject => subject.Id).ToList();

            var found = type switch
            {
                CatalogEntityTypes.BusinessDomain => await context.BusinessDomains.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.SoftwareSystem => await context.SoftwareSystems.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Component => await context.Components.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Api => await context.Apis.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Resource => await context.Resources.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                InfrastructureEntityTypes.Blueprint => await context.Blueprints.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                _ => []
            };

            foreach (var entity in found)
                names[entity.Id] = entity.Name.ToString();
        }

        return names;
    }
}
