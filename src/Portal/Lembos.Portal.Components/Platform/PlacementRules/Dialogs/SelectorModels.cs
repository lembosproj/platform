using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.PlacementRules.Dialogs;

/// <summary>
/// A workload selector being written. Each clause is optional, and together the clauses narrow the match.
/// </summary>
/// <remarks>
/// Held as the pickers' own options rather than as ids, so that a dialog opened on an existing rule shows the names it
/// already matches. Empty fields would read as "matches everything".
/// </remarks>
public sealed class WorkloadSelectorModel
{
    /// <summary>Which type of subject the subject picker lists. It is sent only when a subject is chosen.</summary>
    public string SubjectType { get; set; } = SubjectTypes.Component;

    public CatalogTargetOption? Subject { get; set; }
    public SoftwareSystemOption? System { get; set; }
    public BusinessDomainOption? Domain { get; set; }
    public GroupOption? OwnerGroup { get; set; }
    public string? BlueprintType { get; set; }

    public bool IsEmpty =>
        Subject is null && System is null && Domain is null && OwnerGroup is null && BlueprintType is null;

    public WorkloadSelectorInput ToInput() => new()
    {
        SubjectType = Subject is null ? null : SubjectType,
        SubjectId = Subject?.Id,
        SoftwareSystemId = System?.Id,
        BusinessDomainId = Domain?.Id,
        OwnerGroupId = OwnerGroup?.Id,
        BlueprintType = BlueprintType
    };

    public static WorkloadSelectorModel From(
        IListPlacementRules_PlacementRulesConnection_Nodes_WorkloadSelector selector, PlacementVocabulary names) => new()
        {
            SubjectType = selector.SubjectType?.ToLowerInvariant() ?? SubjectTypes.Component,
            Subject = selector.SubjectId is { } subject
            ? new CatalogTargetOption(subject, names.Subject(selector.SubjectType, subject), selector.SubjectType ?? "")
            : null,
            System = selector.SoftwareSystemId is { } system
            ? new SoftwareSystemOption(system, names.System(system), null)
            : null,
            Domain = selector.BusinessDomainId is { } domain
            ? new BusinessDomainOption(domain, names.Domain(domain), null)
            : null,
            OwnerGroup = selector.OwnerGroupId is { } group ? new GroupOption(group, names.Group(group), null) : null,
            BlueprintType = selector.BlueprintType
        };
}

/// <summary>An environment selector being written.</summary>
public sealed class EnvironmentSelectorModel
{
    public Guid? EnvironmentId { get; set; }
    public string? Stage { get; set; }
    public string? EnvironmentType { get; set; }

    public bool IsEmpty => EnvironmentId is null && Stage is null && EnvironmentType is null;

    public EnvironmentSelectorInput ToInput() => new()
    {
        EnvironmentId = EnvironmentId,
        Stage = Stage,
        EnvironmentType = EnvironmentType
    };

    public static EnvironmentSelectorModel From(
        IListPlacementRules_PlacementRulesConnection_Nodes_EnvironmentSelector selector) => new()
        {
            EnvironmentId = selector.EnvironmentId,
            Stage = selector.Stage,
            EnvironmentType = selector.EnvironmentType
        };
}
