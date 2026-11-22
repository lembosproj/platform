namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>An Azure subscription in its cloud, and the storage where its levels keep their state (ADR011).</summary>
public sealed class AzureSubscriptionTarget : ExecutionTarget
{
    private AzureSubscriptionConnection _connection = null!;

    // EF Core
    private AzureSubscriptionTarget() { }

    internal AzureSubscriptionTarget(Basics basics, AzureSubscriptionConnection connection, AzureStateStorage? stateStorage)
        : base(basics, connection)
    {
        _connection = connection;
        StateStorage = stateStorage;
    }

    public override AzureSubscriptionConnection Connection => _connection;

    /// <summary>Null while no location is given. State in Azure is refused here until one is.</summary>
    public AzureStateStorage? StateStorage { get; private set; }

    /// <summary>
    /// Also asks for a check. The check reads the state container, so what it last found says nothing about another
    /// one.
    /// </summary>
    public void SetStateStorage(AzureStateStorage? stateStorage, Guid? modifiedByUserId)
    {
        EnsureRegistered();

        if (StateStorage == stateStorage)
            return;

        StateStorage = stateStorage;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ExecutionTargetStateStorageChangedDomainEvent(Id, Name.ToString()));
        InvalidateVerification();
        AskForCheck();
    }

    public override void SetStateStore(StateStore? stateStore, Guid? modifiedByUserId) =>
        SetStateStorage(
            stateStore is null ? null : stateStore as AzureStateStorage ?? throw stateStore.RefusedBy(Name, Type), modifiedByUserId);

    private protected override void Reconnect(ExecutionTargetConnection connection) =>
        _connection = (AzureSubscriptionConnection)connection;
}
