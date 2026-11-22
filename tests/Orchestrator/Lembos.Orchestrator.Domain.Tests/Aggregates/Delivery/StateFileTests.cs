using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// The state Lembos keeps at one address: a version per write, under the lock the writing work holds, never another
/// lineage or an older serial (ADR012).
/// </summary>
[TestClass]
public class StateFileTests
{
    private static readonly Guid Holder = Guid.CreateVersion7();

    private static StateLock LockFor(Guid holder, string id = "lock-1") => new(id, $$"""{"ID":"{{id}}"}""", holder, DateTimeOffset.UtcNow);

    private static StateVersion Version(long serial, string lineage = "lineage-1", Guid? writtenBy = null, string digest = "sha256:a") =>
        new(serial, lineage, 10, digest, $"file::states/{serial}", writtenBy ?? Holder, DateTimeOffset.UtcNow);

    private static StateFile Locked()
    {
        var file = new StateFile("env/eu/subject", null);
        file.TryLock(LockFor(Holder));
        return file;
    }

    // Why: two runs writing one state is how resources come to exist that nothing records; the second must be told who
    // holds it, which is what Terraform prints.
    [TestMethod]
    public void ALockHeldByOneRun_IsNotTakenByAnother_WhoIsToldWhoHoldsIt()
    {
        // Given
        var file = Locked();
        var other = LockFor(Guid.CreateVersion7(), "lock-2");

        // When
        var held = file.TryLock(other);

        // Then
        Assert.AreEqual("lock-1", held.Id);
        Assert.AreEqual(Holder, file.Lock!.HolderId);
        Assert.AreEqual("lock-1", file.TryLock(LockFor(Holder)).Id);
    }

    [TestMethod]
    public void AWrite_UnderTheLock_IsKeptAsTheLatest_AndAgainIsAlreadyKept()
    {
        // Given
        var file = Locked();

        // When
        file.Write(Version(1), "lock-1");
        file.Write(Version(2, digest: "sha256:b"), "lock-1");
        file.Write(Version(2, digest: "sha256:b"), "lock-1");

        // Then
        Assert.AreEqual(2, file.Versions.Count);
        Assert.AreEqual(2, file.Latest!.Serial);
    }

    // Why: a write without the lock, or under another's, is work that never read what it overwrites.
    [TestMethod]
    public void AWrite_WithoutTheLockItHolds_IsRefused()
    {
        var unlocked = new StateFile("env/eu/subject", null);
        var locked = Locked();

        Assert.ThrowsExactly<OrchestratorDomainException>(() => unlocked.Write(Version(1), "lock-1"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => locked.Write(Version(1), "lock-2"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => locked.Write(Version(1, writtenBy: Guid.CreateVersion7()), "lock-1"));
    }

    // Why: another lineage describes other infrastructure, and an older serial was written from state older than what is
    // kept; either would replace the record of what stands — Terraform's own refusal, kept here.
    [TestMethod]
    public void AWrite_OfAnotherLineage_OrAnOlderSerial_IsRefused()
    {
        // Given
        var file = Locked();
        file.Write(Version(5), "lock-1");

        // Then
        Assert.Contains("lineage", Assert.ThrowsExactly<OrchestratorDomainException>(() => file.Write(Version(6, "lineage-2"), "lock-1")).Message);
        Assert.Contains("serial 5", Assert.ThrowsExactly<OrchestratorDomainException>(() => file.Write(Version(4, digest: "sha256:b"), "lock-1")).Message);
    }

    [TestMethod]
    public void TheOldestVersions_GoOnceMoreAreWritten_AndAreSaidSoTheirObjectsGoToo()
    {
        // Given
        var file = Locked();

        for (var serial = 1; serial <= StateFile.KeptVersions; serial++)
            file.Write(Version(serial, digest: $"sha256:{serial}"), "lock-1");

        // When
        var dropped = file.Write(Version(StateFile.KeptVersions + 1, digest: "sha256:new"), "lock-1");

        // Then
        Assert.AreEqual(1, dropped.Single().Serial);
        Assert.AreEqual(StateFile.KeptVersions, file.Versions.Count);
        Assert.AreEqual(2, file.Versions[0].Serial);
    }

    [TestMethod]
    public void TheRunHoldingTheLock_ReleasesIt_AndNoOtherLockDoes()
    {
        var file = Locked();

        Assert.ThrowsExactly<OrchestratorDomainException>(() => file.Unlock("lock-2"));
        file.Unlock("lock-1");
        file.Unlock("lock-1");

        Assert.IsNull(file.Lock);
    }

    // Why: work that ended without releasing its lock leaves all work after it refused; releasing it is somebody's act,
    // and the trail keeps who.
    [TestMethod]
    public void AForceUnlock_ReleasesAnyLock_AndIsAudited()
    {
        // Given
        var file = Locked();
        file.ClearDomainEvents();
        var admin = Guid.CreateVersion7();

        // When
        file.ForceUnlock(admin);

        // Then
        Assert.IsNull(file.Lock);
        Assert.AreEqual(admin, file.LastModifiedById);
        Assert.IsInstanceOfType<StateFileForceUnlockedDomainEvent>(file.DomainEvents!.Single());
        Assert.ThrowsExactly<OrchestratorDomainException>(() => file.ForceUnlock(Guid.Empty));
    }
}
