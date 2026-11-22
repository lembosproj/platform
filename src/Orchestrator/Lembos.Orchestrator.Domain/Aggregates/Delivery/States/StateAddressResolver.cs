using Lembos.Core.Delivery;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

/// <summary>
/// The address Terraform keeps an instance's state at: one for an environment's foundation, one per slot for a slot's
/// level, and one per subject in its slot for anything else (ADR012).
/// </summary>
/// <remarks>
/// Worked out here, not by the Worker, so the platform's store and a backend in a target use one name. It is made of
/// ids only, so a rename does not move it. The foundation is keyed by its environment, because every slot shares it.
/// </remarks>
public static class StateAddressResolver
{
    public static string AddressOf(InstanceType instanceType, Guid environmentId, string slotName, Guid subjectId) =>
        instanceType switch
        {
            InstanceType.Foundation => $"{environmentId:N}/foundation",
            InstanceType.Slot => $"{environmentId:N}/{slotName}/slot",
            _ => $"{environmentId:N}/{slotName}/{subjectId:N}"
        };

    /// <summary>
    /// What an address made by <see cref="AddressOf"/> keeps the state of. Null for an address it did not make.
    /// </summary>
    public static StateAddress? Parse(string address) => address.Split('/') switch
    {
        [var environment, "foundation"] when Guid.TryParseExact(environment, "N", out var environmentId) =>
            new StateAddress(environmentId, null, null),
        [var environment, var slot, "slot"] when Guid.TryParseExact(environment, "N", out var environmentId) =>
            new StateAddress(environmentId, slot, null),
        [var environment, var slot, var subject] when Guid.TryParseExact(environment, "N", out var environmentId)
                                                      && Guid.TryParseExact(subject, "N", out var subjectId) =>
            new StateAddress(environmentId, slot, subjectId),
        _ => null
    };
}

/// <summary>The parts of an address <see cref="StateAddressResolver"/> made.</summary>
/// <param name="SlotName">Null for the environment's foundation, which every slot shares.</param>
/// <param name="SubjectId">The component or the resource. Null for a level of the environment.</param>
public sealed record StateAddress(Guid EnvironmentId, string? SlotName, Guid? SubjectId);
