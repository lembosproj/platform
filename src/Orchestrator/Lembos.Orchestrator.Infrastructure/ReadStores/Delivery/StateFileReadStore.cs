using System.Text.Json;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class StateFileReadStore(OrchestratorDbContext context) : IStateFileReadStore
{
    public async Task<StateFileModel?> GetByAddressAsync(string address, CancellationToken ct = default) =>
        await context.StateFiles.AsNoTracking().FirstOrDefaultAsync(file => file.Address == address, ct) is { } file
            ? (await MapAsync([file], ct))[0]
            : null;

    public async Task<IReadOnlyList<StateFileModel>> ListForSlotAsync(
        Guid environmentId,
        string slotName,
        CancellationToken ct = default)
    {
        // The addresses work keeps state at, so a slot's are found by what they begin with: its level's and its workloads'.
        var slot = $"{environmentId:N}/{slotName.Trim().ToLowerInvariant()}/";

        var files = await context.StateFiles.AsNoTracking()
            .Where(file => file.Address.StartsWith(slot))
            .ToListAsync(ct);

        // The slot's own level first, which everything placed there stands on, then the workloads by name.
        return
        [
            .. (await MapAsync(files, ct))
                .OrderBy(file => file.Instance?.InstanceType == InstanceType.Slot ? 0 : 1)
                .ThenBy(file => file.Instance?.SubjectName, StringComparer.Ordinal)
        ];
    }

    public Task<StateFileModel?> GetForFoundationAsync(Guid environmentId, CancellationToken ct = default) =>
        GetByAddressAsync(StateAddressResolver.AddressOf(InstanceType.Foundation, environmentId, string.Empty, Guid.Empty), ct);

    public Task<StateFileModel?> GetForWorkloadAsync(
        Guid environmentId,
        string slotName,
        Guid subjectId,
        CancellationToken ct = default) =>
        // A component's and a resource's addresses are made alike, of ids alone, so either names the subject here.
        GetByAddressAsync(StateAddressResolver.AddressOf(InstanceType.Resource, environmentId, slotName, subjectId), ct);

    /// <summary>
    /// The files as read models, each saying what it keeps the state of. An address is made of ids, so the workloads
    /// it names are looked up for a page of files at once.
    /// </summary>
    private async Task<IReadOnlyList<StateFileModel>> MapAsync(IReadOnlyList<StateFile> files, CancellationToken ct)
    {
        var addresses = files.ToDictionary(file => file.Id, file => StateAddressResolver.Parse(file.Address));
        var subjectIds = addresses.Values.Select(address => address?.SubjectId).OfType<Guid>().Distinct().ToList();

        var components = subjectIds.Count == 0
            ? []
            : (await context.Components.AsNoTracking()
                .Where(component => subjectIds.Contains(component.Id))
                .Select(component => new { component.Id, component.Name })
                .ToListAsync(ct))
            .ToDictionary(component => component.Id, component => component.Name.ToString());
        var resources = subjectIds.Count == 0
            ? []
            : (await context.Resources.AsNoTracking()
                .Where(resource => subjectIds.Contains(resource.Id))
                .Select(resource => new { resource.Id, resource.Name })
                .ToListAsync(ct))
            .ToDictionary(resource => resource.Id, resource => resource.Name.ToString());

        StateFileInstanceDto? KeepsOf(StateAddress? address) => address switch
        {
            null => null,
            { SlotName: null } => new StateFileInstanceDto(InstanceType.Foundation, null, null, null),
            { SubjectId: null } => new StateFileInstanceDto(InstanceType.Slot, address.SlotName, null, null),
            { SubjectId: { } id } when resources.TryGetValue(id, out var name) =>
                new StateFileInstanceDto(InstanceType.Resource, address.SlotName, id, name),
            { SubjectId: { } id } =>
                new StateFileInstanceDto(InstanceType.Component, address.SlotName, id, components.GetValueOrDefault(id))
        };

        return
        [
            .. files.Select(file => new StateFileModel(
                file.Id,
                file.Address,
                [
                    .. file.Versions.Reverse().Select(version => new StateVersionModel(
                        version.Serial, version.Lineage, version.Bytes, version.Digest, version.WrittenById, version.WrittenAt))
                ],
                file.Lock is { } held
                    ? new StateLockModel(held.Id, held.HolderId, held.LockedAt, Said(held.Info, "Who"), Said(held.Info, "Operation"))
                    : null,
                file.Latest?.WrittenAt,
                KeepsOf(addresses[file.Id])))
        ];
    }

    /// <summary>One field of Terraform's lock info, when Terraform sent it.</summary>
    private static string? Said(string info, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(info);

            return document.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
