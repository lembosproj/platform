using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog;

/// <summary>
/// Refuses archiving a catalogue entry that live spec versions read from, and names them.
/// </summary>
/// <remarks>
/// The catalogue holds the dependency edges, but the delivery side does not consult them. Without this guard,
/// archiving a database that three services read from succeeds without a warning, and each service fails at its next
/// deployment.
/// <para>
/// <b>The refusal names the versions.</b> A message that says only "in use" leaves the reader to find out by what. On
/// a large catalogue that means asking other people. The reference is stored as a typed pointer so that the platform
/// can answer this in one lookup.
/// </para>
/// <para>
/// The guard throws an <c>OrchestratorDomainException</c>. The error filter already maps it to <c>Conflict</c>, so
/// the Portal shows it in the reader's own words, like every other refusal that means "what you asked for is not
/// possible now" and not "what you typed is wrong". There is no new exception type, because one that mapped to the
/// same code would be a second way to say one thing.
/// </para>
/// </remarks>
internal static class CatalogArchiveGuard
{
    public static async ValueTask EnsureNoLiveSpecReferencesAsync(
        IInstanceSpecReader specs,
        EntityRef target,
        string describe,
        CancellationToken cancellationToken)
    {
        var references = await specs.ListInServiceReferencesToAsync(target, cancellationToken);
        if (references.Count == 0)
            return;

        var named = references.Select(reference =>
            $"{reference.SubjectQualifiedName} {reference.VersionTag} " +
            $"(reads {string.Join(", ", reference.OutputKeys)})");

        throw new OrchestratorDomainException(
            $"{describe} cannot be archived: {references.Count} spec " +
            $"version{(references.Count == 1 ? "" : "s")} still in service read from it — "
            + string.Join("; ", named)
            + ". Withdraw or republish them first.");
    }
}
