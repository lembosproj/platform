using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An environment's foundation is an instance of its own (ADR005): one landing zone per environment, out of date on what
/// it is built from and on nothing a slot does.
/// </summary>
[TestClass]
public class FoundationInstanceTests
{
    private static EnvironmentDesiredState Desired(string signature = "env-a") =>
        new(EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()), signature,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null);

    private static EnvironmentObservedState Built(EnvironmentDesiredState desired) =>
        new(desired.EnvironmentVersionRef, desired.Signature, desired.BlueprintVersionRef, desired.InputsJson,
            HealthStatus.Healthy, "provision");

    private static FoundationInstance AFoundation(EnvironmentDesiredState desired) =>
        new(EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), desired, Guid.CreateVersion7(), null);

    // Why: a landing zone out of date is the foundation's — the one thing every slot shares — and asking it to be built
    // from something else is exactly what should say so.
    [TestMethod]
    public void AFoundation_IsOutOfDate_OnWhatItIsBuiltFrom()
    {
        // Given
        var desired = Desired();
        var foundation = AFoundation(desired);
        foundation.RecordObservedState(Built(desired), DateTimeOffset.UtcNow, null);
        foundation.ClearDomainEvents();

        // When
        foundation.SetDesiredState(Desired("env-b"), null);

        // Then
        Assert.IsTrue(foundation.IsOutOfDate);
        var behind = foundation.DomainEvents!.OfType<EnvironmentInstanceOutOfDateDomainEvent>().Single();
        Assert.IsNull(behind.SlotName);
        StringAssert.StartsWith(behind.Describe(), "The foundation is out of date");
    }

    // Why: a torn-down landing zone comes back as the same instance, so its deployments — the builds, the teardown, the
    // builds after — read as one line; one still standing has nothing to come back from.
    [TestMethod]
    public void AFoundation_IsReinstatedOnlyOnceTornDown()
    {
        // Given
        var desired = Desired();
        var foundation = AFoundation(desired);
        foundation.RecordObservedState(Built(desired), DateTimeOffset.UtcNow, null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => foundation.Reinstate(Desired("env-b"), null));

        foundation.StartTerminating(null);
        foundation.CompleteTermination(null);
        foundation.Reinstate(Desired("env-b"), null);

        Assert.AreEqual(InstanceLifecycle.Pending, foundation.Lifecycle);
        Assert.AreEqual("env-b", foundation.Desired.Signature);
        Assert.IsTrue(foundation.Observed.IsAbsent);
    }
}
