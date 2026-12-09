using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Delivery.States;

/// <summary>State the platform keeps at one address: its versions, newest first, and the work holding it.</summary>
/// <param name="Instance">
/// What this is the state of, worked out from its address. Null for an address that the platform did not make.
/// </param>
public sealed record StateFileModel(
    Guid Id,
    string Address,
    IReadOnlyList<StateVersionModel> Versions,
    StateLockModel? Lock,
    DateTimeOffset? LastWrittenAt,
    StateFileInstanceDto? Instance);

/// <summary>
/// What a kept state is the state of: an environment's foundation, a slot's level, or a workload in a slot.
/// </summary>
/// <param name="InstanceType"><c>Foundation</c>, <c>Slot</c>, or the <c>Component</c> or <c>Resource</c> placed there.</param>
/// <param name="SlotName">The slot; null for the foundation, which every slot shares.</param>
/// <param name="SubjectId">The component or the resource; null for a level.</param>
/// <param name="SubjectName">Its qualified name; null for a level, or where it is gone.</param>
public sealed record StateFileInstanceDto(InstanceType InstanceType, string? SlotName, Guid? SubjectId, string? SubjectName);

/// <summary>
/// One version of kept state, as a group wrote it. It never holds the content, which only the group's tool reads.
/// </summary>
/// <param name="WrittenById">The group execution that wrote it.</param>
public sealed record StateVersionModel(
    long Serial, string Lineage, long Bytes, string Digest, Guid WrittenById, DateTimeOffset WrittenAt);

/// <summary>The lock a group execution holds, and who Terraform said it was for.</summary>
/// <param name="HolderId">The group execution holding it.</param>
/// <param name="Who">Terraform's <c>Who</c>: the user and host it ran as.</param>
/// <param name="Operation">Terraform's operation — <c>OperationTypeApply</c>, <c>OperationTypePlan</c>.</param>
public sealed record StateLockModel(string Id, Guid HolderId, DateTimeOffset LockedAt, string? Who, string? Operation);

public interface IStateFileReadStore
{
    Task<StateFileModel?> GetByAddressAsync(string address, CancellationToken ct = default);

    /// <summary>
    /// Every state kept for what is built in one slot of an environment: its slot's level and the workloads placed
    /// there. It leaves out the foundation's state, which every slot shares and the foundation shows.
    /// </summary>
    Task<IReadOnlyList<StateFileModel>> ListForSlotAsync(Guid environmentId, string slotName, CancellationToken ct = default);

    /// <summary>The state kept for an environment's foundation; null where none is.</summary>
    Task<StateFileModel?> GetForFoundationAsync(Guid environmentId, CancellationToken ct = default);

    /// <summary>
    /// The state kept for a component or a resource in one slot, at the address that its work writes. Null when none is
    /// kept. A chart keeps no state, and nor does a level that keeps its state in its target.
    /// </summary>
    Task<StateFileModel?> GetForWorkloadAsync(Guid environmentId, string slotName, Guid subjectId, CancellationToken ct = default);
}

/// <summary>The state kept at one address, or null where none is.</summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetStateFileQuery(string Address) : IQuery<GetStateFileQuery, StateFileModel?>;

internal sealed class GetStateFileQueryHandler(IStateFileReadStore store)
    : IRequestHandler<GetStateFileQuery, ValueTask<StateFileModel?>>
{
    public async ValueTask<StateFileModel?> Handle(GetStateFileQuery request, CancellationToken cancellationToken) =>
        await store.GetByAddressAsync(request.Address, cancellationToken);
}

/// <summary>
/// The state kept for a component or a resource in one slot, at the address that its work writes. Null when none is.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetWorkloadStateFileQuery(Guid EnvironmentId, string SlotName, Guid SubjectId)
    : IQuery<GetWorkloadStateFileQuery, StateFileModel?>;

internal sealed class GetWorkloadStateFileQueryHandler(IStateFileReadStore store)
    : IRequestHandler<GetWorkloadStateFileQuery, ValueTask<StateFileModel?>>
{
    public async ValueTask<StateFileModel?> Handle(GetWorkloadStateFileQuery request, CancellationToken cancellationToken) =>
        await store.GetForWorkloadAsync(request.EnvironmentId, request.SlotName, request.SubjectId, cancellationToken);
}

/// <summary>Every state kept for one slot of an environment: its slot's level and the workloads placed there.</summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record ListSlotStateFilesQuery(Guid EnvironmentId, string SlotName)
    : IQuery<ListSlotStateFilesQuery, IReadOnlyList<StateFileModel>>;

internal sealed class ListSlotStateFilesQueryHandler(IStateFileReadStore store)
    : IRequestHandler<ListSlotStateFilesQuery, ValueTask<IReadOnlyList<StateFileModel>>>
{
    public async ValueTask<IReadOnlyList<StateFileModel>> Handle(ListSlotStateFilesQuery request, CancellationToken cancellationToken) =>
        await store.ListForSlotAsync(request.EnvironmentId, request.SlotName, cancellationToken);
}

/// <summary>The state kept for an environment's foundation, which every slot shares; null where none is.</summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetFoundationStateFileQuery(Guid EnvironmentId) : IQuery<GetFoundationStateFileQuery, StateFileModel?>;

internal sealed class GetFoundationStateFileQueryHandler(IStateFileReadStore store)
    : IRequestHandler<GetFoundationStateFileQuery, ValueTask<StateFileModel?>>
{
    public async ValueTask<StateFileModel?> Handle(GetFoundationStateFileQuery request, CancellationToken cancellationToken) =>
        await store.GetForFoundationAsync(request.EnvironmentId, cancellationToken);
}
