using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

internal sealed class CredentialRepository(OrchestratorDbContext context) : ICredentialRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Credential Add(Credential credential) => context.Credentials.Add(credential).Entity;

    public void Update(Credential credential) => context.Credentials.Update(credential);

    public void Remove(Credential credential) => context.Credentials.Remove(credential);

    public Task<Credential?> GetAsync(Guid id, CancellationToken ct = default) =>
        Whole().FirstOrDefaultAsync(credential => credential.Id == id, ct);

    public Task<Credential?> GetByNameAsync(string name, CancellationToken ct = default)
    {
        if (!QualifiedName.TryParse(name, out var qualified))
            return Task.FromResult<Credential?>(null);

        return Whole().FirstOrDefaultAsync(
            credential => credential.Name.Namespace == qualified.Namespace && credential.Name.Name == qualified.Name,
            ct);
    }

    public async Task<IReadOnlyList<Credential>> GetOpeningAsync(
        BlueprintArtifactSourceType sourceType,
        CancellationToken ct = default) =>
        await Whole()
            .Where(credential => credential.SourceAccess.Any(access => access.SourceType == sourceType))
            .ToListAsync(ct);

    public Task<Credential?> GetReadingDirectoryAsync(CancellationToken ct = default) =>
        Whole().FirstOrDefaultAsync(credential => credential.Directory != null, ct);

    public Task<Credential?> GetSlackAppAsync(CancellationToken ct = default) =>
        Whole().FirstOrDefaultAsync(credential => credential.Notifies && credential.Type == CredentialType.SlackApp, ct);

    public Task<Credential?> GetTeamsBotAsync(CancellationToken ct = default) =>
        Whole().FirstOrDefaultAsync(credential => credential.Notifies && credential.Type == CredentialType.TeamsBot, ct);

    public Task<Credential?> GetSendingMailAsync(CancellationToken ct = default) =>
        Whole().FirstOrDefaultAsync(credential => credential.SendsMail, ct);

    private IQueryable<Credential> Whole() =>
        context.Credentials
            .Include(credential => credential.SourceAccess)
            .Include(credential => credential.Directory);
}
