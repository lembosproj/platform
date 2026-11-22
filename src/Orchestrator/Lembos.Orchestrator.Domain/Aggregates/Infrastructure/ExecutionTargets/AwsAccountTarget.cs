namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>An AWS account in its partition, and the bucket where its levels keep their state (ADR011).</summary>
public sealed class AwsAccountTarget : ExecutionTarget
{
    private AwsAccountConnection _connection = null!;

    // EF Core
    private AwsAccountTarget() { }

    internal AwsAccountTarget(Basics basics, AwsAccountConnection connection, StateBucket? stateBucket)
        : base(basics, connection)
    {
        _connection = connection;
        StateBucket = stateBucket;
    }

    public override AwsAccountConnection Connection => _connection;

    /// <summary>Null means the platform makes a bucket in the account on first use.</summary>
    public StateBucket? StateBucket { get; private set; }

    public void SetStateBucket(StateBucket? stateBucket, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (StateBucket == stateBucket)
            return;

        StateBucket = stateBucket;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetStateBucketChangedDomainEvent(Id, Name.ToString()));
    }

    public override void SetStateStore(StateStore? stateStore, Guid? modifiedByUserId) =>
        SetStateBucket(stateStore is null ? null : stateStore as StateBucket ?? throw stateStore.RefusedBy(Name, Type), modifiedByUserId);

    private protected override void Reconnect(ExecutionTargetConnection connection) =>
        _connection = (AwsAccountConnection)connection;
}
