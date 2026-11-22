using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

/// <remarks>Every mutation returns the execution target, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ExecutionTargetMutations
{
    /// <summary>Connects a cloud account or a standalone cluster.</summary>
    /// <remarks>
    /// A new credential's material goes in and never comes back. The returned model names the credential, and only a
    /// session issued to a step returns anything usable.
    /// </remarks>
    [Operation<RegisterExecutionTargetCommand>]
    public static async Task<ExecutionTargetModel?> RegisterExecutionTargetAsync(
        RegisterExecutionTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<RegisterExecutionTargetCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>Moves where the target is reached, leaving its credential untouched.</summary>
    [Operation<UpdateExecutionTargetConnectionCommand>]
    public static async Task<ExecutionTargetModel?> UpdateExecutionTargetConnectionAsync(
        UpdateExecutionTargetConnectionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateExecutionTargetConnectionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Names another credential to authenticate with, leaving the connection untouched.</summary>
    [Operation<ChangeExecutionTargetCredentialCommand>]
    public static async Task<ExecutionTargetModel?> ChangeExecutionTargetCredentialAsync(
        ChangeExecutionTargetCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeExecutionTargetCredentialCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Issues short-lived credentials for one target. The only field that returns anything usable.
    /// </summary>
    /// <remarks>
    /// A mutation rather than a query, because it mints something with a lifetime and writes an audit row.
    /// </remarks>
    [Operation<IssueExecutionTargetSessionCommand>]
    public static async Task<ExecutionTargetSession> IssueExecutionTargetSessionAsync(
        IssueExecutionTargetSessionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueExecutionTargetSessionCommand, ExecutionTargetSession>(
            input, cancellationToken);

    [Operation<RequestExecutionTargetCheckCommand>]
    public static async Task<ExecutionTargetModel?> RequestExecutionTargetCheckAsync(
        RequestExecutionTargetCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RequestExecutionTargetCheckCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordExecutionTargetVerificationCommand>]
    public static async Task<ExecutionTargetModel?> RecordExecutionTargetVerificationAsync(
        RecordExecutionTargetVerificationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordExecutionTargetVerificationCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RenameExecutionTargetCommand>]
    public static async Task<ExecutionTargetModel?> RenameExecutionTargetAsync(
        RenameExecutionTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameExecutionTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateExecutionTargetDescriptionCommand>]
    public static async Task<ExecutionTargetModel?> UpdateExecutionTargetDescriptionAsync(
        UpdateExecutionTargetDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateExecutionTargetDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the whole capability set. The capabilities are the routing key.</summary>
    [Operation<ReplaceExecutionTargetCapabilitiesCommand>]
    public static async Task<ExecutionTargetModel?> ReplaceExecutionTargetCapabilitiesAsync(
        ReplaceExecutionTargetCapabilitiesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceExecutionTargetCapabilitiesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeExecutionTargetOwnerCommand>]
    public static async Task<ExecutionTargetModel?> ChangeExecutionTargetOwnerAsync(
        ChangeExecutionTargetOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeExecutionTargetOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Stops the target accepting new work without decommissioning it.</summary>
    [Operation<DrainExecutionTargetCommand>]
    public static async Task<ExecutionTargetModel?> DrainExecutionTargetAsync(
        DrainExecutionTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DrainExecutionTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ActivateExecutionTargetCommand>]
    public static async Task<ExecutionTargetModel?> ActivateExecutionTargetAsync(
        ActivateExecutionTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ActivateExecutionTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Retires the target permanently.</summary>
    [Operation<DecommissionExecutionTargetCommand>]
    public static async Task<ExecutionTargetModel?> DecommissionExecutionTargetAsync(
        DecommissionExecutionTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DecommissionExecutionTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<ExecutionTargetModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetExecutionTargetByIdQuery, ExecutionTargetModel?>(
            new GetExecutionTargetByIdQuery(id), cancellationToken);
}

/// <summary>
/// Where a target is, as input. It is <c>@oneOf</c>, with a member per target type the platform registers (see
/// ADR009).
/// </summary>
public sealed class ExecutionTargetConnectionInputType : InputObjectType<ExecutionTargetConnectionInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<ExecutionTargetConnectionInput> descriptor) =>
        descriptor.OneOf();
}

/// <summary>
/// What a target authenticates with, as input. It is <c>@oneOf</c>: an existing credential or a new one.
/// </summary>
public sealed class TargetCredentialInputType : InputObjectType<TargetCredentialInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<TargetCredentialInput> descriptor) =>
        descriptor.OneOf();
}
