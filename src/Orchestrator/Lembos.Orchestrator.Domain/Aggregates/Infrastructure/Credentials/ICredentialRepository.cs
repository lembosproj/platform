using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>Reading <see cref="Credential"/> without the means to change it.</summary>
public interface ICredentialReader
{
    Task<Credential?> GetAsync(Guid id, CancellationToken ct = default);
}

public interface ICredentialRepository : IRepository<Credential>, ICredentialReader
{
    Task<Credential?> GetByNameAsync(string name, CancellationToken ct = default);

    /// <summary>
    /// Every credential that opens one type of source, with what it opens — for a source to be matched against.
    /// </summary>
    /// <remarks>
    /// Not narrowed by prefix: only <see cref="Credential.MostSpecificFor"/> decides which one applies.
    /// </remarks>
    Task<IReadOnlyList<Credential>> GetOpeningAsync(
        BlueprintArtifactSourceType sourceType,
        CancellationToken ct = default);

    /// <summary>The credential the platform's directory is read with, or null when none is (ADR010).</summary>
    Task<Credential?> GetReadingDirectoryAsync(CancellationToken ct = default);

    /// <summary>The Slack app the platform's notifications are posted with, if the installation names one.</summary>
    /// <remarks>A relay that also notifies offers email, and is issued as the platform's mail is (ADR019).</remarks>
    Task<Credential?> GetSlackAppAsync(CancellationToken ct = default);

    /// <summary>The Teams bot the platform's notifications are posted with, if the installation names one.</summary>
    Task<Credential?> GetTeamsBotAsync(CancellationToken ct = default);

    /// <summary>The relay the platform's mail is sent through, as the installation names it; null if none.</summary>
    Task<Credential?> GetSendingMailAsync(CancellationToken ct = default);

    Credential Add(Credential credential);
    void Update(Credential credential);
    void Remove(Credential credential);
}
