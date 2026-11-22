using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class StateFileRepository(OrchestratorDbContext context) : IStateFileRepository
{
    public IUnitOfWork UnitOfWork => context;

    public void Add(StateFile file) => context.StateFiles.Add(file);

    public void Update(StateFile file) => context.StateFiles.Update(file);

    public void Remove(StateFile file) => context.StateFiles.Remove(file);

    public Task<StateFile?> GetByAddressAsync(string address, CancellationToken ct = default) =>
        context.StateFiles.FirstOrDefaultAsync(file => file.Address == address, ct);
}
