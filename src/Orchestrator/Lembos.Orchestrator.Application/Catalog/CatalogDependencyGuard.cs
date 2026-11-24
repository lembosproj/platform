using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog;

/// <summary>
/// Refuses removing a dependency that the subject's spec versions still in service read outputs from, and names them.
/// </summary>
/// <remarks>
/// A spec reads only the entries its subject declares a dependency on (ADR014). Removing one that a published version
/// reads would succeed without a word, and that version's next placement would then read nothing in its place. The
/// refusal names the versions, as <see cref="CatalogArchiveGuard"/> does, so the reader knows what to republish.
/// </remarks>
internal static class CatalogDependencyGuard
{
    public static async ValueTask EnsureNoReadDependencyRemovedAsync(
        IInstanceSpecReader specs,
        EntityRef subject,
        IEnumerable<CatalogDependency> before,
        IEnumerable<CatalogDependency> after,
        CancellationToken cancellationToken)
    {
        var removed = Targets(before).Except(Targets(after)).ToHashSet();
        if (removed.Count == 0)
            return;

        var reads = (await specs.ListInServiceDependencyReadsAsync([subject], cancellationToken))
            .Where(read => removed.Contains(read.Target))
            .ToList();

        if (reads.Count == 0)
            return;

        var named = reads.Select(read =>
            $"version {read.VersionTag} reads {string.Join(", ", read.OutputKeys)} from {read.Target.Type} {read.Target.Id}");

        throw new OrchestratorDomainException(
            "A dependency that a spec version in service reads cannot be removed: "
            + string.Join("; ", named)
            + ". Publish a version that no longer reads it, or withdraw the version, first.");
    }

    /// <summary>Only a <c>DependsOn</c> edge is read by a spec, so only removing one can break a version.</summary>
    private static IEnumerable<EntityRef> Targets(IEnumerable<CatalogDependency> dependencies) =>
        dependencies.Where(dependency => dependency.Type == CatalogDependencyType.DependsOn).Select(dependency => dependency.Target);
}
