using Lembos.Orchestrator.Application.Infrastructure.Credentials;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;

internal static class CredentialDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, CredentialModel>> GetCredentialByIdAsync(
        IReadOnlyList<Guid> keys,
        ICredentialReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
