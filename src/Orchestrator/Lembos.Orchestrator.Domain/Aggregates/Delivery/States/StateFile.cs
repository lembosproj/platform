using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

/// <summary>
/// The Terraform state the platform keeps at one address: the versions its tool wrote, and the lock a group execution
/// holds on it (ADR012).
/// </summary>
/// <remarks>
/// The first work to lock or write an address creates it. It keeps versions, not overwrites, because a failed write
/// with nothing before it leaves resources running that nothing knows about. The store keeps each version's bytes as
/// an immutable, encrypted object, and this keeps which object is which.
/// </remarks>
public sealed class StateFile : AuditableEntity<Principal>, IAggregateRoot
{
    /// <summary>How many versions are kept. The oldest are dropped as new ones are written.</summary>
    public const int KeptVersions = 20;

    public string Address { get; private set; } = null!;

    private readonly List<StateVersion> _versions = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<StateVersion> Versions => _versions.AsReadOnly();

    public StateVersion? Latest => _versions.Count == 0 ? null : _versions[^1];

    /// <summary>
    /// Whether the latest version records no resources. False where nothing was written yet, and for a version written
    /// before its resources were counted.
    /// </summary>
    public bool HoldsNothing => Latest is { Resources: 0 };

    /// <summary>Null while no group execution holds the lock.</summary>
    public StateLock? Lock { get; private set; }

    // EF Core
    private StateFile() { }

    public StateFile(string address, Guid? createdById)
        : base(createdById)
    {
        Address = string.IsNullOrWhiteSpace(address)
            ? throw new OrchestratorDomainException("State is kept at an address.")
            : address.Trim();
    }

    /// <summary>
    /// Takes the lock for <paramref name="requested"/>'s holder. While any lock is held, nothing is taken and the held
    /// lock is returned, so the caller can tell its own from another holder's.
    /// </summary>
    /// <returns>The lock held after the attempt: the one asked for where it was taken.</returns>
    public StateLock TryLock(StateLock requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        if (Lock is { } held)
            return held;

        Lock = requested;
        Touch(null);
        RaiseDomainEvent(new StateFileLockedDomainEvent(Id, Address, requested.Id, requested.HolderId));

        return requested;
    }

    /// <summary>Releases the lock that <paramref name="lockId"/> names. Does nothing when no lock is held.</summary>
    public void Unlock(string lockId)
    {
        if (Lock is null)
            return;

        if (!string.Equals(Lock.Id, lockId, StringComparison.Ordinal))
        {
            throw new OrchestratorDomainException(
                $"The state at {Address} is locked by {Lock.HolderId} under lock {Lock.Id}, not {lockId}.");
        }

        var released = Lock;
        Lock = null;
        Touch(null);
        RaiseDomainEvent(new StateFileUnlockedDomainEvent(Id, Address, released.Id, released.HolderId));
    }

    /// <summary>
    /// Releases a lock, whoever holds it. It is for work that ended without releasing its lock, which blocks all later
    /// work. A person does it, and it is audited.
    /// </summary>
    public void ForceUnlock(Guid modifiedByUserId)
    {
        if (modifiedByUserId == Guid.Empty)
            throw new OrchestratorDomainException("A force-unlock is somebody's act, and names who did it.");

        if (Lock is not { } released)
            return;

        Lock = null;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new StateFileForceUnlockedDomainEvent(Id, Address, released.Id, released.HolderId));
    }

    /// <summary>
    /// Records a version that the lock's holder wrote under that lock. The same version written again is ignored.
    /// </summary>
    /// <returns>The versions no longer kept, whose objects the store removes.</returns>
    /// <exception cref="OrchestratorDomainException">
    /// Written without the lock, or with another lineage or an older serial than the latest. Terraform refuses the same
    /// to avoid overwriting state it did not read.
    /// </exception>
    public IReadOnlyList<StateVersion> Write(StateVersion version, string? lockId)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (Lock is null || !string.Equals(Lock.Id, lockId, StringComparison.Ordinal))
        {
            throw new OrchestratorDomainException(
                Lock is null
                    ? $"The state at {Address} is written under its lock, and none is held."
                    : $"The state at {Address} is locked by {Lock.HolderId} under lock {Lock.Id}, not {lockId ?? "none"}.");
        }

        if (Lock.HolderId != version.WrittenById)
            throw new OrchestratorDomainException($"The state at {Address} is held by {Lock.HolderId}, not {version.WrittenById}.");

        if (Latest is { } latest)
        {
            if (latest.Serial == version.Serial && latest.Digest == version.Digest)
                return [];

            if (!string.Equals(latest.Lineage, version.Lineage, StringComparison.Ordinal))
            {
                throw new OrchestratorDomainException(
                    $"The state at {Address} is lineage {latest.Lineage}, and this is {version.Lineage}: it describes other "
                    + "infrastructure, and would replace the record of what stands.");
            }

            if (version.Serial < latest.Serial)
            {
                throw new OrchestratorDomainException(
                    $"The state at {Address} is at serial {latest.Serial}, and this is {version.Serial}: it was written "
                    + "from state older than what is kept.");
            }
        }

        _versions.Add(version);
        Touch(null);
        RaiseDomainEvent(new StateFileWrittenDomainEvent(Id, Address, version.Serial, version.WrittenById));

        var dropped = _versions.GetRange(0, Math.Max(0, _versions.Count - KeptVersions));
        _versions.RemoveRange(0, dropped.Count);

        return dropped;
    }
}

/// <summary>One version of a state, as the holder of its lock wrote it.</summary>
/// <param name="Serial">Terraform's own count of the writes to this lineage.</param>
/// <param name="Lineage">The id Terraform gave the state when it was first written. One per thing it describes.</param>
/// <param name="ObjectKey">Where the store keeps the encrypted bytes. Only the store reads it.</param>
/// <param name="Digest"><c>sha256:</c> and the hex of the bytes as written.</param>
/// <param name="Resources">
/// How many resources it records, without what the module only reads. Null for a version written before they were
/// counted.
/// </param>
public sealed record StateVersion(
    long Serial,
    string Lineage,
    long Bytes,
    string Digest,
    string ObjectKey,
    Guid WrittenById,
    DateTimeOffset WrittenAt,
    int? Resources = null)
{
    public long Serial { get; } = Serial >= 0 ? Serial : throw new OrchestratorDomainException("A state's serial is never negative.");

    public string Lineage { get; } = string.IsNullOrWhiteSpace(Lineage)
        ? throw new OrchestratorDomainException("A state names its lineage.")
        : Lineage;
}

/// <summary>A lock a group execution holds on a state, as Terraform asked for it.</summary>
/// <param name="Id">The id Terraform made for it, which every write and the release name.</param>
/// <param name="Info">
/// What Terraform sent with it: who, for which operation, and when. Work that is refused gets it back.
/// </param>
public sealed record StateLock(string Id, string Info, Guid HolderId, DateTimeOffset LockedAt)
{
    public string Id { get; } = string.IsNullOrWhiteSpace(Id)
        ? throw new OrchestratorDomainException("A state lock has an id.")
        : Id.Trim();
}
