using Lembos.Core;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.PlacementRules;

/// <summary>
/// What a placement rule's ids mean, and the rule written as a sentence.
/// </summary>
/// <remarks>
/// <b>A selector is ids, and a reader checks a rule by its names.</b> A reader cannot compare "component 01a0c406…"
/// with the thing somebody is trying to place, but can compare "checkout/checkout-bff". So every population that a
/// selector can point into is fetched once and resolved here. An id that nothing resolves reads as the type of thing it
/// is rather than as a GUID. That is what a reader without permission to list that population sees.
/// <para>
/// It is built from whatever came back. Each population is gated on its own read permission, and a reader who lacks
/// one should lose those names, not the page.
/// </para>
/// </remarks>
public sealed class PlacementVocabulary
{
    public static PlacementVocabulary Empty { get; } = new(null);

    private readonly Dictionary<Guid, string> _environments = [];
    private readonly Dictionary<Guid, string> _domains = [];
    private readonly Dictionary<Guid, string> _systems = [];
    private readonly Dictionary<Guid, string> _groups = [];
    private readonly Dictionary<Guid, string> _components = [];
    private readonly Dictionary<Guid, string> _resources = [];

    public PlacementVocabulary(IListPlacementVocabularyResult? data)
    {
        Environments = [.. data?.EnvironmentsConnection?.Nodes ?? []];

        foreach (var environment in Environments)
            _environments[environment.Id] = environment.QualifiedName;
        foreach (var domain in data?.BusinessDomainsConnection?.Nodes ?? [])
            _domains[domain.Id] = domain.QualifiedName;
        foreach (var system in data?.SoftwareSystemsConnection?.Nodes ?? [])
            _systems[system.Id] = system.QualifiedName;
        foreach (var group in data?.GroupsConnection?.Nodes ?? [])
            _groups[group.Id] = group.Name;
        foreach (var component in data?.ComponentsConnection?.Nodes ?? [])
            _components[component.Id] = component.QualifiedName;
        foreach (var resource in data?.ResourcesConnection?.Nodes ?? [])
            _resources[resource.Id] = resource.QualifiedName;
    }

    /// <summary>Every environment the reader may see, for pickers.</summary>
    public IReadOnlyList<IListPlacementVocabulary_EnvironmentsConnection_Nodes> Environments { get; }

    public string Environment(Guid id) => _environments.GetValueOrDefault(id, "an environment");

    public string Domain(Guid id) => _domains.GetValueOrDefault(id, "a business domain");

    public string System(Guid id) => _systems.GetValueOrDefault(id, "a software system");

    public string Group(Guid id) => _groups.GetValueOrDefault(id, "a group");

    public string Subject(string? type, Guid id) => type?.ToLowerInvariant() switch
    {
        SubjectTypes.Component => _components.GetValueOrDefault(id, "a component"),
        SubjectTypes.Resource => _resources.GetValueOrDefault(id, "a resource"),
        _ => $"{Article.Before(type)}"
    };

    /// <summary>Where a subject's own page is, when it is a type that the Portal has a page for.</summary>
    public static string? SubjectHref(string? type, Guid id) => type?.ToLowerInvariant() switch
    {
        SubjectTypes.Component => EntityTypes.Components.HrefFor(id),
        SubjectTypes.Resource => EntityTypes.Resources.HrefFor(id),
        _ => null
    };

    /// <summary>
    /// The workload half, as the clauses that narrow it. Empty means the rule matches every workload.
    /// </summary>
    public IReadOnlyList<string> Clauses(IListPlacementRules_PlacementRulesConnection_Nodes_WorkloadSelector selector)
    {
        var clauses = new List<string>();

        if (selector is { SubjectId: { } subjectId })
            clauses.Add(Subject(selector.SubjectType, subjectId));
        if (selector.SoftwareSystemId is { } system)
            clauses.Add($"in {System(system)}");
        if (selector.BusinessDomainId is { } domain)
            clauses.Add($"in {Domain(domain)}");
        if (selector.OwnerGroupId is { } group)
            clauses.Add($"owned by {Group(group)}");
        if (selector.BlueprintType is { Length: > 0 } blueprintType)
            clauses.Add($"{blueprintType.ToLowerInvariant()}s");

        return clauses;
    }

    /// <summary>The environment half, as the clauses that narrow it. Empty means every environment.</summary>
    public IReadOnlyList<string> Clauses(IListPlacementRules_PlacementRulesConnection_Nodes_EnvironmentSelector selector)
    {
        var clauses = new List<string>();

        if (selector.EnvironmentId is { } environment)
            clauses.Add(Environment(environment));
        if (selector.Stage is { Length: > 0 } stage)
            clauses.Add(EnvironmentStages.Label(stage).ToLowerInvariant());
        if (selector.EnvironmentType is { Length: > 0 } type)
            clauses.Add(type.ToLowerInvariant());

        return clauses;
    }

    public string Workloads(IListPlacementRules_PlacementRulesConnection_Nodes_WorkloadSelector selector) =>
        Clauses(selector) is { Count: > 0 } clauses ? string.Join(", ", clauses) : "every workload";

    public string EnvironmentsMatched(IListPlacementRules_PlacementRulesConnection_Nodes_EnvironmentSelector selector) =>
        Clauses(selector) is { Count: > 0 } clauses ? string.Join(", ", clauses) : "every environment";

    /// <summary>The whole rule in one line: "Allow checkout/checkout-bff into production".</summary>
    public string Sentence(IPlacementRuleDetail rule) =>
        $"{(rule.Mode == PlacementMode.Deny ? "Deny" : "Allow")} {Workloads(rule.WorkloadSelector)} "
        + $"into {EnvironmentsMatched(rule.EnvironmentSelector)}";
}

/// <summary>The two modes, as a form sends them.</summary>
public static class PlacementModes
{
    public const string Allow = nameof(PlacementMode.Allow);
    public const string Deny = nameof(PlacementMode.Deny);

    public static IReadOnlyList<string> All { get; } = [Allow, Deny];

    public static bool IsDeny(string? mode) => string.Equals(mode, Deny, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The rule statuses, as a filter asks for them.</summary>
public static class PlacementRuleStatuses
{
    /// <summary>The statuses a filter offers — the names an argument takes, in the schema's order.</summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<PlacementRuleStatus>();
}

/// <summary>What a workload selector's subject can be, as the domain's entity types spell them.</summary>
public static class SubjectTypes
{
    public const string Component = "component";
    public const string Resource = "resource";
}
