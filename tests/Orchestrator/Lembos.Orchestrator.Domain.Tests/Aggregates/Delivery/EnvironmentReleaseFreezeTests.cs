using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An environment that stops every release at its stops while something there is troubleshot (ADR015).
/// </summary>
[TestClass]
public class EnvironmentReleaseFreezeTests
{
    private static Environment CreateEnvironment() =>
        new(QualifiedName.In("payments", "prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            Guid.CreateVersion7(), null, null);

    // Why: lifting a freeze nobody can explain is guesswork — the reason is what a waiting release shows.
    [TestMethod]
    public void FreezingWithoutAReason_IsRefused()
    {
        // Given
        var environment = CreateEnvironment();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => environment.FreezeReleases("  ", null));
        Assert.IsFalse(environment.ReleasesFrozen);
    }

    // Why: the unfrozen event is what sends every waiting release on; a second freeze or lift raising it again would
    // advance releases twice, and the first freeze's reason and time would be overwritten.
    [TestMethod]
    public void FreezingAndLifting_EachHappenOnce()
    {
        // Given
        var environment = CreateEnvironment();
        var by = Guid.CreateVersion7();

        // When
        environment.FreezeReleases("Incident 4711 — checkout latency.", by);
        var frozenAt = environment.ReleasesFrozenAt;
        environment.FreezeReleases("Another reason.", by);

        // Then
        Assert.AreEqual(frozenAt, environment.ReleasesFrozenAt);
        Assert.AreEqual("Incident 4711 — checkout latency.", environment.ReleaseFreezeReason);
        Assert.AreEqual(by, environment.ReleasesFrozenByUserId);
        Assert.HasCount(1, environment.DomainEvents!.OfType<EnvironmentReleasesFrozenDomainEvent>());

        // When
        environment.UnfreezeReleases(by);
        environment.UnfreezeReleases(by);

        // Then
        Assert.IsFalse(environment.ReleasesFrozen);
        Assert.IsNull(environment.ReleaseFreezeReason);
        Assert.HasCount(1, environment.DomainEvents!.OfType<EnvironmentReleasesUnfrozenDomainEvent>());
    }
}
