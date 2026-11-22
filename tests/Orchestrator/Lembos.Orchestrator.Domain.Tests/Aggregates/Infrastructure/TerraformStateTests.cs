using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// Where a Terraform level keeps its state: with Lembos, or one record per backend holding only its own settings, and
/// answered under its key only by the type of target that backend keeps state in (ADR011).
/// </summary>
[TestClass]
public class TerraformStateTests
{
    // Why: each backend keeps state in one kind of place — a bucket in an account, a Secret in a cluster. Named under a
    // key another type answers, a level would publish and fail at its first run.
    [TestMethod]
    public void ABackend_UnderAKeyOfAnotherTypeOfTarget_IsRefused()
    {
        Assert.Contains("AWS account", Assert.ThrowsExactly<OrchestratorDomainException>(() => new S3State(TargetKey.Cluster)).Message);
        Assert.Contains("a cluster", Assert.ThrowsExactly<OrchestratorDomainException>(() => new KubernetesState(TargetKey.Parse("aws"))).Message);
        Assert.Contains("subscription", Assert.ThrowsExactly<OrchestratorDomainException>(() => new AzureRmState(TargetKey.Parse("aws"))).Message);
        Assert.Contains("GCP project", Assert.ThrowsExactly<OrchestratorDomainException>(() => new GcsState(TargetKey.Parse("azure"))).Message);
    }

    [TestMethod]
    public void AClusterKeepsState_UnderAClusterKey()
    {
        // When
        var cluster = new KubernetesState(TargetKey.Parse("kubernetes.ops"), " tfstate ");

        // Then
        Assert.AreEqual(TargetKey.Parse("kubernetes.ops"), cluster.Key);
        Assert.AreEqual("tfstate", cluster.Namespace);
    }

    // Why: unlocked state is how two runs silently overwrite each other, so S3 state is always locked — in the table
    // every level shares unless its author names another.
    [TestMethod]
    public void S3State_IsLockedInTheSharedTable_UnlessItSaysOtherwise()
    {
        // When
        var shared = new S3State(TargetKey.Parse("aws"), prefix: "/platform/");
        var lockfile = new S3State(TargetKey.Parse("aws"), new LockfileLock());

        // Then
        Assert.AreEqual(DynamoTableLock.Default, shared.Lock);
        Assert.AreEqual("platform", shared.Prefix);
        Assert.IsInstanceOfType<LockfileLock>(lockfile.Lock);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new DynamoTableLock(" "));
    }

    // Why: another backend, or another place in one, finds no state where what stands was built; how a bucket is locked
    // moves nothing, and refusing a change of lock would block an edit that is safe.
    [TestMethod]
    public void State_MovesWithItsBackendAndItsPlace_NotWithItsLock()
    {
        var aws = new S3State(TargetKey.Parse("aws"));

        Assert.IsTrue(TerraformState.Platform.Moves(aws));
        Assert.IsTrue(new S3State(TargetKey.Parse("aws"), prefix: "platform").Moves(aws));
        Assert.IsTrue(new KubernetesState(TargetKey.Cluster, "a").Moves(new KubernetesState(TargetKey.Cluster, "b")));
        Assert.IsFalse(new S3State(TargetKey.Parse("aws"), new LockfileLock()).Moves(aws));
        Assert.IsFalse(TerraformState.Platform.Moves(new PlatformState()));
        Assert.IsTrue(new AzureRmState(TargetKey.Parse("azure"), "/platform/").Moves(new AzureRmState(TargetKey.Parse("azure"))));
        Assert.IsFalse(new AzureRmState(TargetKey.Parse("azure"), "/platform/").Moves(new AzureRmState(TargetKey.Parse("azure"), "platform")));
        Assert.IsTrue(new GcsState(TargetKey.Parse("gcp"), "platform").Moves(new GcsState(TargetKey.Parse("gcp"))));
        Assert.IsFalse(new GcsState(TargetKey.Parse("gcp"), "/platform/").Moves(new GcsState(TargetKey.Parse("gcp"), "platform")));
        Assert.IsTrue(new GcsState(TargetKey.Parse("gcp")).Moves(new AzureRmState(TargetKey.Parse("azure"))));
    }
}
