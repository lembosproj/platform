using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// What the latest drift check found at a placement is the placement's to keep (ADR005): it reads drifted while what was
/// found describes what stands, and stops when a deployment replaces what was checked.
/// </summary>
[TestClass]
public class DriftFindingTests
{
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static WorkloadInstance ALivePlacement()
    {
        var desired = new DesiredState(
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null, null, null);
        var instance = WorkloadInstance.For(
            InstanceType.Resource, EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), Environment,
            Guid.CreateVersion7(), "eu", desired, Guid.CreateVersion7(), null);

        instance.RecordObservedState(
            new ObservedState(desired.BlueprintVersionRef, null, null, HealthStatus.Healthy, "execution-agent"),
            DateTimeOffset.UtcNow);
        Deploy(instance);

        return instance;
    }

    private static Deployment Deploy(WorkloadInstance instance)
    {
        var deployment = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
            instance.Desired.BlueprintVersionRef, BlueprintToolType.Terraform,
            new TerraformContext(TerraformState.Platform, "env/eu/resource", []), null, null, null, null, null, []);

        instance.RecordDeployment(deployment, rollsBack: false, null);
        return deployment;
    }

    private static DriftFinding Found(WorkloadInstance instance, int count, string? fingerprint = null) =>
        new(instance.Deployment!.MadeBy, EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()),
            DateTimeOffset.UtcNow, count, count > 0 ? fingerprint ?? $"found {count}" : null);

    // Why: drift was only the versions differing, which a change made by hand against the cloud never makes. A check
    // that found one has to make the placement read drifted, or the finding is recorded and nobody is shown it.
    [TestMethod]
    public void AFindingOfChanges_MakesThePlacementDrifted_AndSaysSoOnce()
    {
        // Given
        var instance = ALivePlacement();
        instance.ClearDomainEvents();
        Assert.IsFalse(instance.HasDrifted);

        // When
        instance.RecordDriftCheck(Found(instance, 2), null);

        // Then
        Assert.IsTrue(instance.HasDrifted);
        Assert.IsFalse(instance.VersionsDiffer);
        Assert.AreEqual(2, instance.CurrentDrift!.Count);
        Assert.HasCount(1, instance.DomainEvents!.OfType<WorkloadInstanceDriftDetectedDomainEvent>());
    }

    // Why: a check read what stands, so it is the latest report on the placement; left out, "Last observed" would read
    // hours old beside a check made a minute ago. It read no health, so when the placement was last healthy stays.
    [TestMethod]
    public void AFinding_IsTheLatestObservation_ButSaysNothingOfHealth()
    {
        // Given
        var instance = ALivePlacement();
        var healthy = instance.LastHealthyAt;
        var finding = Found(instance, 0) with { CheckedAt = instance.ObservedAt!.Value.AddHours(15) };

        // When
        instance.RecordDriftCheck(finding, null);

        // Then
        Assert.AreEqual(finding.CheckedAt, instance.ObservedAt);
        Assert.AreEqual(healthy, instance.LastHealthyAt);
    }

    // Why: a check that finds nothing after one that found changes is how drift is seen to be put right; left drifted,
    // the placement would read wrong until its next deploy.
    [TestMethod]
    public void AFindingOfNothing_AfterChanges_ResolvesTheDrift()
    {
        // Given
        var instance = ALivePlacement();
        instance.RecordDriftCheck(Found(instance, 3), null);
        instance.ClearDomainEvents();

        // When
        instance.RecordDriftCheck(Found(instance, 0), null);

        // Then
        Assert.IsFalse(instance.HasDrifted);
        Assert.HasCount(1, instance.DomainEvents!.OfType<WorkloadInstanceDriftResolvedDomainEvent>());
    }

    // Why: the worker records a finding at least once (ADR007); recorded again, it must not bump the token or say the
    // placement drifted a second time.
    [TestMethod]
    public void TheSameFindingAgain_ChangesNothing()
    {
        // Given
        var instance = ALivePlacement();
        var finding = Found(instance, 1);
        instance.RecordDriftCheck(finding, null);
        var token = instance.ConcurrencyToken;
        instance.ClearDomainEvents();

        // When
        instance.RecordDriftCheck(finding with { }, null);

        // Then
        Assert.AreEqual(token, instance.ConcurrencyToken);
        Assert.IsEmpty(instance.DomainEvents ?? []);
    }

    // Why: a deploy puts back what the tool built, so what an earlier check found says nothing of what stands after it;
    // kept as drift, the placement would read drifted until somebody asked again.
    [TestMethod]
    public void ANewDeployment_EndsWhatTheLastCheckFound()
    {
        // Given
        var instance = ALivePlacement();
        instance.RecordDriftCheck(Found(instance, 2), null);

        // When
        Deploy(instance);

        // Then
        Assert.IsNull(instance.CurrentDrift);
        Assert.IsFalse(instance.HasDrifted);
        Assert.IsNotNull(instance.DriftFinding);
    }

    // Why: a check that ran while a deploy replaced what it read found something about what is gone; recorded, it would
    // describe the new deployment with the old one's changes.
    [TestMethod]
    public void AFindingOfADeploymentNoLongerStanding_IsNotKept()
    {
        // Given
        var instance = ALivePlacement();
        var stale = Found(instance, 4);
        Deploy(instance);

        // When
        instance.RecordDriftCheck(stale, null);

        // Then
        Assert.IsNull(instance.DriftFinding);
        Assert.IsFalse(instance.HasDrifted);
    }

    // Why: the sweep checks every few hours. The same drift found by each check would tell its owners of it again and
    // again for as long as it lasted; other drift is news, and is told.
    [TestMethod]
    public void TheSameDriftFoundAgain_IsNotToldAgain_ButOtherDriftIs()
    {
        // Given
        var instance = ALivePlacement();
        instance.RecordDriftCheck(Found(instance, 2, "a"), null);
        instance.ClearDomainEvents();

        // When
        instance.RecordDriftCheck(Found(instance, 2, "a"), null);

        // Then
        Assert.IsEmpty(instance.DomainEvents ?? []);

        // When
        instance.RecordDriftCheck(Found(instance, 3, "b"), null);

        // Then
        var told = instance.DomainEvents!.OfType<WorkloadInstanceDriftDetectedDomainEvent>().Single();
        Assert.AreEqual(3, told.Count);
        Assert.AreEqual(instance.DriftFinding!.MadeBy.Id, told.CheckId);
    }

    // Why: a deploy applies what the tool builds over what was changed by hand. Its owners were told it drifted, so they
    // are told it was put back, or what they were told would stay open for ever.
    [TestMethod]
    public void ADeploymentOverDrift_PutsItBack_AndSaysSo()
    {
        // Given
        var instance = ALivePlacement();
        instance.RecordDriftCheck(Found(instance, 2), null);
        instance.ClearDomainEvents();

        // When
        Deploy(instance);

        // Then
        var resolved = instance.DomainEvents!.OfType<WorkloadInstanceDriftResolvedDomainEvent>().Single();
        Assert.AreEqual(nameof(DriftResolution.Deployment), resolved.ResolvedBy);
    }

    // Why: a deployment where no drift was found puts nothing back; saying it did would settle nothing and read as news.
    [TestMethod]
    public void ADeploymentWithNoDrift_SaysNothingOfIt()
    {
        // Given
        var instance = ALivePlacement();
        instance.RecordDriftCheck(Found(instance, 0), null);
        instance.ClearDomainEvents();

        // When
        Deploy(instance);

        // Then
        Assert.IsEmpty(instance.DomainEvents!.OfType<WorkloadInstanceDriftResolvedDomainEvent>());
    }

    // Why: the sweep asks what is due on every run. A placement checked a moment ago checked again would cost its cloud
    // account or cluster a read for nothing; one never checked, or checked longer ago than the interval, is due.
    [TestMethod]
    public void ACheckIsDue_WhereNoneWasMade_OrTheLatestIsOlderThanTheInterval()
    {
        // Given
        var instance = ALivePlacement();
        var interval = TimeSpan.FromHours(6);
        var now = DateTimeOffset.UtcNow;

        // Then
        Assert.IsTrue(instance.DriftCheckDue(now, interval));
        Assert.IsFalse(instance.DriftCheckDue(now, TimeSpan.Zero));

        // When
        instance.RecordDriftCheck(Found(instance, 0) with { CheckedAt = now.AddHours(-1) }, null);

        // Then
        Assert.IsFalse(instance.DriftCheckDue(now, interval));
        Assert.IsTrue(instance.DriftCheckDue(now.AddHours(5), interval));
    }

    // Why: the fingerprint says whether two checks found the same drift. Built from values, a computed attribute that
    // changes on every refresh would make each check's finding news.
    [TestMethod]
    public void AReportsFingerprint_NamesWhatChanged_NotTheValues()
    {
        // Given
        DriftReport Report(string before, params string[] attributes) =>
            new([new DriftedResource("aws_s3_bucket.logs", DriftChange.Changed, attributes, before, "{}")]);

        // Then
        Assert.AreEqual(Report("""{"acl":"a"}""", "acl").Fingerprint, Report("""{"acl":"b"}""", "acl").Fingerprint);
        Assert.AreNotEqual(Report("{}", "acl").Fingerprint, Report("{}", "acl", "tags").Fingerprint);
        Assert.IsNull(new DriftReport([]).Fingerprint);
    }
}
