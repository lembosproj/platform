using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

/// <remarks>Every mutation's payload holds the execution target, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ExecutionTargetMutations
{
    /// <summary>Connects a cloud account or a standalone cluster.</summary>
    /// <remarks>
    /// A new credential's material goes in and never comes back. The returned model names the credential, and only a
    /// session issued to a step returns anything usable.
    /// </remarks>
    [Operation<RegisterExecutionTargetCommand>]
    public static Task<ExecutionTargetPayload> RegisterExecutionTargetAsync(
        RegisterExecutionTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<RegisterExecutionTargetCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>Moves where the target is reached, leaving its credential untouched.</summary>
    [Operation<UpdateExecutionTargetConnectionCommand>]
    public static Task<ExecutionTargetPayload> UpdateExecutionTargetConnectionAsync(
        UpdateExecutionTargetConnectionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateExecutionTargetConnectionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>Names another credential to authenticate with, leaving the connection untouched.</summary>
    [Operation<ChangeExecutionTargetCredentialCommand>]
    public static Task<ExecutionTargetPayload> ChangeExecutionTargetCredentialAsync(
        ChangeExecutionTargetCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeExecutionTargetCredentialCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>
    /// Issues short-lived credentials for one target. The only field that returns anything usable.
    /// </summary>
    /// <remarks>
    /// A mutation rather than a query, because it mints something with a lifetime and writes an audit row.
    /// </remarks>
    [Operation<IssueExecutionTargetSessionCommand>]
    public static Task<ExecutionTargetSessionPayload> IssueExecutionTargetSessionAsync(
        IssueExecutionTargetSessionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueExecutionTargetSessionCommand, ExecutionTargetSession>(input, cancellationToken),
            ExecutionTargetSessionPayload.Of,
            ExecutionTargetSessionPayload.Refused);

    [Operation<RequestExecutionTargetCheckCommand>]
    public static Task<ExecutionTargetPayload> RequestExecutionTargetCheckAsync(
        RequestExecutionTargetCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RequestExecutionTargetCheckCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    [Operation<RecordExecutionTargetVerificationCommand>]
    public static Task<ExecutionTargetPayload> RecordExecutionTargetVerificationAsync(
        RecordExecutionTargetVerificationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordExecutionTargetVerificationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    [Operation<RenameExecutionTargetCommand>]
    public static Task<ExecutionTargetPayload> RenameExecutionTargetAsync(
        RenameExecutionTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameExecutionTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    [Operation<UpdateExecutionTargetDescriptionCommand>]
    public static Task<ExecutionTargetPayload> UpdateExecutionTargetDescriptionAsync(
        UpdateExecutionTargetDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateExecutionTargetDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>Replaces the whole capability set. The capabilities are the routing key.</summary>
    [Operation<ReplaceExecutionTargetCapabilitiesCommand>]
    public static Task<ExecutionTargetPayload> ReplaceExecutionTargetCapabilitiesAsync(
        ReplaceExecutionTargetCapabilitiesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceExecutionTargetCapabilitiesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    [Operation<ChangeExecutionTargetOwnerCommand>]
    public static Task<ExecutionTargetPayload> ChangeExecutionTargetOwnerAsync(
        ChangeExecutionTargetOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeExecutionTargetOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>Stops the target accepting new work without decommissioning it.</summary>
    [Operation<DrainExecutionTargetCommand>]
    public static Task<ExecutionTargetPayload> DrainExecutionTargetAsync(
        DrainExecutionTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DrainExecutionTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    [Operation<ActivateExecutionTargetCommand>]
    public static Task<ExecutionTargetPayload> ActivateExecutionTargetAsync(
        ActivateExecutionTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ActivateExecutionTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);

    /// <summary>Retires the target permanently.</summary>
    [Operation<DecommissionExecutionTargetCommand>]
    public static Task<ExecutionTargetPayload> DecommissionExecutionTargetAsync(
        DecommissionExecutionTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DecommissionExecutionTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ExecutionTargetPayload.Of, ExecutionTargetPayload.Refused);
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

public sealed record ExecutionTargetPayload(ExecutionTargetModel? ExecutionTarget, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ExecutionTargetPayload Of(ExecutionTargetModel? executionTarget) => new(executionTarget, []);

    internal static ExecutionTargetPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record ExecutionTargetSessionPayload(ExecutionTargetSession? ExecutionTargetSession, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static ExecutionTargetSessionPayload Of(ExecutionTargetSession executionTargetSession) => new(executionTargetSession, []);

    internal static ExecutionTargetSessionPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
