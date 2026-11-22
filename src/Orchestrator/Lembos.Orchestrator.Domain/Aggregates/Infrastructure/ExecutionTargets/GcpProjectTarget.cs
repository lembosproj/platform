namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>A GCP project in its universe, and the bucket where its levels keep their state (ADR011).</summary>
public sealed class GcpProjectTarget : ExecutionTarget
{
    private GcpProjectConnection _connection = null!;

    // EF Core
    private GcpProjectTarget() { }

    internal GcpProjectTarget(Basics basics, GcpProjectConnection connection, GcsStateBucket? stateBucket)
        : base(basics, connection)
    {
        _connection = connection;
        StateBucket = stateBucket;
    }

    public override GcpProjectConnection Connection => _connection;

    /// <summary>Null while no location is given. State in Cloud Storage is refused here until one is.</summary>
    public GcsStateBucket? StateBucket { get; private set; }

    /// <summary>
    /// Also asks for a check. The check reads the bucket, so what it last found says nothing about another one.
    /// </summary>
    public void SetStateBucket(GcsStateBucket? stateBucket, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (StateBucket == stateBucket)
            return;

        StateBucket = stateBucket;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetStateBucketChangedDomainEvent(Id, Name.ToString()));
        InvalidateVerification();
        AskForCheck();
    }

    public override void SetStateStore(StateStore? stateStore, Guid? modifiedByUserId) =>
        SetStateBucket(stateStore is null ? null : stateStore as GcsStateBucket ?? throw stateStore.RefusedBy(Name, Type), modifiedByUserId);

    private protected override void Reconnect(ExecutionTargetConnection connection) =>
        _connection = (GcpProjectConnection)connection;
}
