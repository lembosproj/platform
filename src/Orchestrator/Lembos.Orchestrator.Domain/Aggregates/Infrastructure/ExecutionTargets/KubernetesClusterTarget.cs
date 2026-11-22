namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// A Kubernetes cluster, or one namespace of it. It is registered when somebody else runs the cluster, or generated
/// when an environment blueprint built it.
/// </summary>
public sealed class KubernetesClusterTarget : ExecutionTarget
{
    private KubernetesClusterConnection _connection = null!;

    // EF Core
    private KubernetesClusterTarget() { }

    internal KubernetesClusterTarget(Basics basics, KubernetesClusterConnection connection)
        : base(basics, connection) =>
        _connection = connection;

    public override KubernetesClusterConnection Connection => _connection;

    private protected override void Reconnect(ExecutionTargetConnection connection) =>
        _connection = (KubernetesClusterConnection)connection;
}
