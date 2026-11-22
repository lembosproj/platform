namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

public sealed class CloudflareAccountTarget : ExecutionTarget
{
    private CloudflareAccountConnection _connection = null!;

    // EF Core
    private CloudflareAccountTarget() { }

    internal CloudflareAccountTarget(Basics basics, CloudflareAccountConnection connection)
        : base(basics, connection) =>
        _connection = connection;

    public override CloudflareAccountConnection Connection => _connection;

    private protected override void Reconnect(ExecutionTargetConnection connection) =>
        _connection = (CloudflareAccountConnection)connection;
}
