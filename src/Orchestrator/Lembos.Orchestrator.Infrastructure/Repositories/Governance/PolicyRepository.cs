using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Governance;

internal sealed class PolicyRepository(OrchestratorDbContext context) : IPolicyRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Policy Add(Policy policy) => context.Policies.Add(policy).Entity;

    public void Update(Policy policy) => context.Policies.Update(policy);

    public Task<Policy?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Policies.Include(policy => policy.Versions)
            .FirstOrDefaultAsync(policy => policy.Id == id, ct);

    public Task<Policy?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Policies.Include(policy => policy.Versions)
            .FirstOrDefaultAsync(policy => policy.Name.Namespace == name.Namespace && policy.Name.Name == name.Name, ct);

    /// <summary>The evaluation path. A suspended policy is left out, so it stops gating.</summary>
    /// <remarks>
    /// The phase is filtered in memory, because it is on the version and the aggregate decides which version is
    /// effective. A platform has tens of policies.
    /// </remarks>
    public async Task<IReadOnlyList<Policy>> GetActiveForPhaseAsync(
        PolicyEvaluationPhase phase,
        CancellationToken ct = default)
    {
        var active = await context.Policies
            .Include(policy => policy.Versions)
            .Where(policy => policy.Status == PolicyStatus.Active)
            .ToListAsync(ct);

        return [.. active.Where(policy => policy.EffectiveVersion?.EvaluationPhase == phase)];
    }

    public Task<PolicyVersion?> GetVersionByIdAsync(Guid policyVersionId, CancellationToken ct = default) =>
        context.PolicyVersions.FirstOrDefaultAsync(version => version.Id == policyVersionId, ct);
}
