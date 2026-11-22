using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// A principal for handler tests.
/// <para>
/// Permissions are empty unless a test gives some: the permission layer is a pipeline behavior, and these tests
/// run handlers directly. Mixing the two would mean a handler test could pass because the permission check
/// happened to be satisfied, which is not what it is asserting. A test gives them only where the handler itself
/// reads them — an approval counted towards the requirement whose permission the approver holds.
/// </para>
/// <para>
/// Reach is absent for a different reason — a principal does not carry it. It is resolved from the database
/// and applied by <see cref="IOwnershipGuard"/>, which a handler test substitutes with
/// <see cref="TestOwnershipGuard"/>.
/// </para>
/// </summary>
internal sealed class TestPrincipal(Guid? principalId) : ICurrentPrincipal
{
    public Guid? PrincipalId { get; } = principalId;

    public IReadOnlyCollection<Permission> Permissions { get; init; } = [];

    public Guid? ActorId { get; init; }
}

/// <summary>
/// Grants or refuses reach outright.
/// <para>
/// The real guard walks the Group hierarchy, and <c>OwnershipGuard</c> has its own tests for that. What the
/// handler tests need to know is only whether reach was <em>asked for</em>, which is what
/// <see cref="Consulted"/> records — a handler that mutates without asking is the failure mode.
/// </para>
/// </summary>
internal sealed class TestOwnershipGuard(bool reaches = true) : IOwnershipGuard
{
    private readonly List<Guid> _consulted = [];

    internal IReadOnlyList<Guid> Consulted => _consulted;

    public ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        string entityDescription,
        CancellationToken cancellationToken = default)
    {
        _consulted.Add(ownerGroupId);

        return reaches
            ? ValueTask.CompletedTask
            : throw new Exceptions.ForbiddenException(
                $"Test guard refuses reach to {entityDescription}.");
    }

    public ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        Domain.SeedWork.EntityRef entity,
        Func<string, string>? describe = null,
        CancellationToken cancellationToken = default) =>
        EnsureReachesAsync(ownerGroupId, describe is null ? entity.ToString() : describe(entity.ToString()), cancellationToken);

    public ValueTask<bool> ReachesAsync(Guid ownerGroupId, CancellationToken cancellationToken = default)
    {
        _consulted.Add(ownerGroupId);
        return ValueTask.FromResult(reaches);
    }
}
