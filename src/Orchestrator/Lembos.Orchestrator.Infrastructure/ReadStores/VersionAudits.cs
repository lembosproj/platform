using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores;

/// <summary>Who started and published versions, for a list of them at once (<see cref="VersionAuditDto"/>).</summary>
/// <remarks>
/// A version keeps its people as bare ids, with no navigation to the Organization module. So they are read here in
/// one query for every version a read returns.
/// </remarks>
internal static class VersionAudits
{
    public static async Task<Func<VersionEntity, VersionAuditDto>> ForAsync(
        OrchestratorDbContext context,
        IEnumerable<VersionEntity> versions,
        CancellationToken ct)
    {
        var ids = versions
            .SelectMany(version => new[] { version.CreatedById, version.PublishedById })
            .OfType<Guid>()
            .Distinct()
            .ToList();

        var people = ids.Count == 0
            ? []
            : (await context.Principals.AsNoTracking().Where(principal => ids.Contains(principal.Id)).ToListAsync(ct))
                .ToDictionary(principal => principal.Id, principal => ReadStoreMapping.ToActor(principal)!);

        return version => new VersionAuditDto(
            version.CreatedAt,
            Of(version.CreatedById),
            version.PublishedAt,
            Of(version.PublishedById),
            version.Status switch
            {
                VersionStatus.Withdrawn => version.WithdrawalReason,
                VersionStatus.Deprecated => version.DeprecationReason,
                _ => null
            });

        ActorDto? Of(Guid? id) => id is { } known ? people.GetValueOrDefault(known) : null;
    }
}
