using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// Which workloads a <see cref="PlacementRule"/> covers. Every field is optional, and an unset field means "any", so
/// an empty selector matches everything.
/// </summary>
/// <remarks>
/// An environment admits a business domain, a group's estate or everything of a shape, almost never one name. One
/// rule says that, instead of a list of names that goes stale as teams are added.
/// </remarks>
public sealed class WorkloadSelector : ValueObject
{
    /// <summary>
    /// Matches any workload. A new instance on each call, not a shared static, because this is an EF owned type and one
    /// instance shared between owners corrupts both.
    /// </summary>
    public static WorkloadSelector Any => new(null, null, null, null, null);

    public EntityRef? BusinessDomainRef { get; private set; }

    public EntityRef? SystemRef { get; private set; }

    /// <summary>One Component or Resource: the narrowest form.</summary>
    public EntityRef? SubjectRef { get; private set; }

    /// <summary>The Group that owns the workloads.</summary>
    public EntityRef? OwnerRef { get; private set; }

    /// <summary>
    /// Lets a rule say "resources go here, components go there" without naming either. Never
    /// <c>Environment</c>.
    /// </summary>
    public BlueprintType? BlueprintType { get; private set; }

    // EF Core
    private WorkloadSelector() { }

    public WorkloadSelector(
        EntityRef? businessDomainRef,
        EntityRef? systemRef,
        EntityRef? subjectRef,
        EntityRef? ownerRef,
        BlueprintType? blueprintType)
    {
        if (businessDomainRef is not null && businessDomainRef.Type != CatalogEntityTypes.BusinessDomain)
            throw new OrchestratorDomainException(
                $"A workload selector's domain reference must be a business domain, not '{businessDomainRef.Type}'.");
        if (systemRef is not null && systemRef.Type != CatalogEntityTypes.SoftwareSystem)
            throw new OrchestratorDomainException(
                $"A workload selector's system reference must be a software system, not '{systemRef.Type}'.");
        if (subjectRef is not null
            && subjectRef.Type != CatalogEntityTypes.Component
            && subjectRef.Type != CatalogEntityTypes.Resource)
        {
            throw new OrchestratorDomainException(
                $"A workload selector may only name a component or a resource, not '{subjectRef.Type}'.");
        }
        if (ownerRef is not null && ownerRef.Type != OrganizationEntityTypes.Group)
            throw new OrchestratorDomainException(
                $"A workload selector's owner reference must be a group, not '{ownerRef.Type}'.");
        if (blueprintType is not null && !Enum.IsDefined(blueprintType.Value))
            throw new OrchestratorDomainException($"Invalid blueprint type '{blueprintType}'.");

        // An Environment blueprint provisions an environment rather than running in one, so a rule
        // admitting one to an environment describes something that cannot happen.
        if (blueprintType == Lembos.Core.Infrastructure.BlueprintType.Environment)
        {
            throw new OrchestratorDomainException(
                "A workload selector cannot select Environment blueprints. An environment is a " +
                "environment, not something placed into one.");
        }

        BusinessDomainRef = businessDomainRef;
        SystemRef = systemRef;
        SubjectRef = subjectRef;
        OwnerRef = ownerRef;
        BlueprintType = blueprintType;
    }

    public bool IsUnrestricted =>
        BusinessDomainRef is null && SystemRef is null && SubjectRef is null
        && OwnerRef is null && BlueprintType is null;

    /// <remarks>
    /// <paramref name="businessDomainRef"/> is the workload's domain as the caller already resolved it, so for a nested
    /// domain the caller has walked the chain. The selector compares one reference and never reads persistence.
    /// </remarks>
    public bool Matches(
        EntityRef? businessDomainRef,
        EntityRef? systemRef,
        EntityRef subjectRef,
        EntityRef? ownerRef,
        BlueprintType blueprintType)
    {
        ArgumentNullException.ThrowIfNull(subjectRef);

        if (BusinessDomainRef is not null && BusinessDomainRef != businessDomainRef)
            return false;
        if (SystemRef is not null && SystemRef != systemRef)
            return false;
        if (SubjectRef is not null && SubjectRef != subjectRef)
            return false;
        if (OwnerRef is not null && OwnerRef != ownerRef)
            return false;

        return BlueprintType is null || BlueprintType == blueprintType;
    }

    /// <summary>How narrow this selector is, so the most specific candidate rule wins.</summary>
    /// <remarks>
    /// The weights are a strict hierarchy, not a tally. Naming one subject outweighs all broader fields together, and
    /// naming a system outweighs domain, owner and blueprint type together.
    /// </remarks>
    public int Specificity =>
        (SubjectRef is null ? 0 : 16)
        + (SystemRef is null ? 0 : 8)
        + (BusinessDomainRef is null ? 0 : 4)
        + (OwnerRef is null ? 0 : 2)
        + (BlueprintType is null ? 0 : 1);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return BusinessDomainRef;
        yield return SystemRef;
        yield return SubjectRef;
        yield return OwnerRef;
        yield return BlueprintType;
    }
}
