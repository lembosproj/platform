using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// A component's releases suspended — every one, or only those into some environments or stages — while something
/// is troubleshot (ADR015).
/// </summary>
[TestClass]
public class InstanceSpecReleaseSuspensionTests
{
    private static readonly Guid Prod = Guid.CreateVersion7();
    private static readonly Guid Staging = Guid.CreateVersion7();

    private static InstanceSpec Spec() =>
        new(InstanceSpecType.Component, EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

    // Why: suspending with nothing picked is the case an incident needs — every release of the component stopped,
    // wherever it was going.
    [TestMethod]
    public void SuspendingWithNothingPicked_HoldsEveryEnvironment()
    {
        // Given
        var spec = Spec();

        // When
        spec.SuspendReleases("Incident 4711.", null, null, null);

        // Then
        Assert.IsTrue(spec.SuspendsReleasesInto(Prod, EnvironmentStage.Production));
        Assert.IsTrue(spec.SuspendsReleasesInto(Staging, EnvironmentStage.Staging));
    }

    // Why: "stop releases to prod, but allow dev, test and stage" — a suspension that held everything would stop the
    // very releases that test the fix.
    [TestMethod]
    public void SuspendingIntoAStage_HoldsOnlyThatStage()
    {
        // Given
        var spec = Spec();

        // When
        spec.SuspendReleases("Incident 4711.", null, ["prod"], null);

        // Then
        Assert.IsTrue(spec.SuspendsReleasesInto(Prod, EnvironmentStage.Production));
        Assert.IsFalse(spec.SuspendsReleasesInto(Staging, EnvironmentStage.Staging));
    }

    // Why: one environment of a stage may be the troubled one; holding every environment of the stage would stop
    // releases where nothing is wrong.
    [TestMethod]
    public void SuspendingIntoAnEnvironment_HoldsOnlyThatEnvironment()
    {
        // Given
        var spec = Spec();

        // When
        spec.SuspendReleases("Incident 4711.", [Prod], null, null);

        // Then
        Assert.IsTrue(spec.SuspendsReleasesInto(Prod, EnvironmentStage.Production));
        Assert.IsFalse(spec.SuspendsReleasesInto(Guid.CreateVersion7(), EnvironmentStage.Production));
    }

    // Why: whoever resumes them has to know what they were for, and a stage nobody has would suspend nothing while
    // looking set.
    [TestMethod]
    public void SuspendingWithoutAReasonOrIntoAStageNobodyHas_IsRefused()
    {
        var spec = Spec();

        Assert.ThrowsExactly<OrchestratorDomainException>(() => spec.SuspendReleases(" ", null, null, null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => spec.SuspendReleases("Why.", null, ["moon"], null));
        Assert.IsFalse(spec.ReleasesSuspended);
    }

    // Why: the resumed event is what sends every waiting release on; resuming twice raising it twice would advance
    // them twice, and resuming must clear the scope so a later suspension does not inherit it.
    [TestMethod]
    public void Resuming_ClearsTheScope_AndHappensOnce()
    {
        // Given
        var spec = Spec();
        spec.SuspendReleases("Incident 4711.", [Prod], ["prod"], null);

        // When
        spec.ResumeReleases(null);
        spec.ResumeReleases(null);

        // Then
        Assert.IsFalse(spec.ReleasesSuspended);
        Assert.IsEmpty(spec.SuspendedEnvironmentIds);
        Assert.IsEmpty(spec.SuspendedStages);
        Assert.HasCount(1, spec.DomainEvents!.OfType<InstanceSpecReleasesResumedDomainEvent>());
    }
}
