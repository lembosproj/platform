using Lembos.Components.Icons;
using Lembos.Core.Authorization;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One aggregate that a module browses: how it is named, which icon it has, its route and the permission that
/// gates it.
/// </summary>
/// <remarks>
/// The single source of truth for those five strings. Written at each place that uses them, they appear four times
/// per aggregate: on the module's landing card, in the page's own header, in its breadcrumb descriptor and in every
/// link built to its detail page. Nothing keeps those copies the same. An aggregate then reads "Business domains"
/// on one screen and "Domains" on the next, while its link points at a third spelling. Declared once here, a rename
/// is one edit and a wrong route is a compile error.
/// <para>
/// <see cref="Built"/> is a field of its own, not implied by whether the kind is listed. The kind rail lists every
/// browsable aggregate the module has, including the ones with no screen yet. A rail that left them out without a
/// word would describe a platform smaller than the real one. "Not built" is a truer answer than a missing entry.
/// </para>
/// </remarks>
/// <param name="Icon">
/// The kind's glyph, from <see cref="LembosIcons"/>. That is one Phosphor set, named after the domain concepts and
/// not after the pictures. Icons picked one by one from a general-purpose set come out mixed in weight and metaphor.
/// The eleven then read as icons chosen separately, not as one vocabulary.
/// </param>
/// <param name="SolidIcon">
/// The same glyph in the heavier weight, for the relations map. A node draws its icon at 22px, and an outline
/// stroke at that size looks like a smudge, not a shape. The same filled glyph beside a table row would be louder
/// than the text it labels. There are two weights because the two jobs are different, not because one of them is
/// decoration.
/// </param>
/// <param name="Built">
/// Whether the kind has pages of its own: a list at <see cref="Href"/> and a detail page at <see cref="HrefFor"/>.
/// False while a screen is not built. Also false for a kind shown only inside its owner's page, such as a release
/// on its system's releases tab or an environment instance on its environment's slot. A link to one by its id
/// alone would open a route that does not exist. The audit log and <c>RelatedLink</c> read it before they link,
/// which is why an entry about a release names it without a link.
/// </param>
/// <param name="Browsable">
/// Whether somebody looks through all items of this kind as a list, so that it gets a rail entry.
/// <para>
/// False for the kinds that are only reached through the thing they belong to. A release belongs to a system, and
/// an environment instance belongs to its environment. They still have labels, icons and a slug, because a tab on
/// the owner's page, a breadcrumb and an audit entry name them. What they do not have is an entry point of their
/// own. One would answer "show me every release" when the question somebody really has is "what happened to mine".
/// </para>
/// <para>
/// This is not the same as <see cref="Built"/>, which says whether pages of its own exist. A kind can be built and
/// not browsable, and a rail that treated the two as one would show something false. The two kinds reached only
/// through their owner are neither, because their screens are their owners' tabs.
/// </para>
/// </param>
/// <param name="Color">
/// The colour this kind is drawn in wherever colour tells kinds apart, not status. Today that is the relations
/// graph and its legend. It is declared here, not in the renderer, because the legend and the picture must agree.
/// A second table written by hand lets them stop agreeing without any warning. For example, a mapping keyed on the
/// singular name matches nothing and renders every node grey, with no error anywhere.
/// </param>
/// <param name="TypeName">
/// What the Orchestrator calls this type: the kebab-case <c>entityType</c> that its announcements carry and its
/// audit entries name. It is here so that a list page can follow every row of its type without a second table that
/// maps slugs to server names. Such a table gets out of step.
/// </param>
/// <param name="Group">
/// The heading it is listed under in the kind rail.
/// <para>
/// A module holds two sorts of thing at once: what a developer's software <em>is</em>, and what happens to it.
/// Listed flat, they read as one list with no structure.
/// </para>
/// <para>
/// The headings are the domain's own Module names where they fit, because a reader who learns that Environments and
/// Runs are Delivery has learned something true about the platform. This does not bring back grouping by bounded
/// context (see <see cref="PortalModule"/>). It only labels a division inside a module whose audience is already
/// decided.
/// </para>
/// </param>
public sealed record EntityType(
    PortalModule Module,
    string Group,
    string Label,
    string Singular,
    string Icon,
    string SolidIcon,
    string Slug,
    string TypeName,
    string ReadPermission,
    string Description,
    Color Color = Color.Primary,
    bool Built = true,
    bool Browsable = true)
{
    /// <summary>The palette token behind <see cref="Color"/>, as in <c>--mud-palette-{token}</c>.</summary>
    public string ColorToken => Color.ToString().ToLowerInvariant();

    /// <summary>The list page, for example <c>/workspace/apis</c>.</summary>
    public string Href => $"/{Module.Root}/{Slug}";

    /// <summary>The detail page for one of them.</summary>
    public string HrefFor(Guid id) => $"{Href}/{id}";

    /// <summary>
    /// The breadcrumb trail for a page showing this kind, optionally naming the entity in view.
    /// </summary>
    public PageDescriptor Descriptor(string? entityName = null) =>
        new(Module, Label, Icon, Slug, entityName);

    /// <summary>
    /// The descriptor for a page that sits under an entity and is not the entity itself, such as a version builder.
    /// </summary>
    /// <remarks>
    /// The entity's own href is worked out here and not passed in, because a sub-page always belongs to the entity
    /// whose id it carries. A caller that could pass a different href could only get it wrong.
    /// </remarks>
    public PageDescriptor SubPageDescriptor(Guid id, string? entityName, string leaf) =>
        new(Module, Label, Icon, Slug, entityName, HrefFor(id), leaf);
}

/// <summary>
/// Every aggregate the Portal can browse, grouped by the module that owns it.
/// </summary>
/// <remarks>
/// Grouped by audience, not by bounded context (see <see cref="PortalModule"/>). Within a module they are ordered
/// by containment, outermost first. A business domain holds software systems, and a software system holds the
/// components, APIs and resources delivered with it. The rail then reads down the same hierarchy that the model
/// describes. A reader who does not know the vocabulary yet meets each term after the thing that contains it, not
/// before.
/// <para>
/// The order is not alphabetical, and not most-used first. Alphabetical order of domain nouns puts the most
/// specialised concept first about half the time. Most-used first opens the module on Components, the middle of
/// the tree, with the two levels above it shown below it on the page.
/// </para>
/// <para>
/// Delivery is split between the two modules. Most of it is under Workspace, and the two exceptions have different
/// reasons. Runs and releases are things a developer starts for software they own ("how far has this release got",
/// "did my database get built"), so browsing them is a Workspace question.
/// </para>
/// <para>
/// <see cref="WorkloadInstances"/> is listed under Platform because the estate view asks a different question. A
/// developer asks "where is my service running", and the component's own page answers it. A platform engineer asks
/// "what has drifted anywhere", which can only be answered across all instances. That is a second question about
/// one aggregate.
/// </para>
/// <para>
/// <see cref="Environments"/> is under Platform for the other reason: <b>its owner is different.</b> An environment
/// is a versioned declaration that the platform owns. <c>Environment</c> → <c>EnvironmentVersion</c> mirrors
/// <c>InstanceSpec</c> → <c>InstanceSpecVersion</c> on the developer's side. A developer does not define one at
/// all. A developer still <em>reaches</em> one, by a deep link from their own component's pages. That follows the
/// entity-page rule and needs no rail entry.
/// </para>
/// <para>
/// Neither is a reason to add a third. <b>A second entry needs a second question, never a second audience for the
/// same question</b>, and a change of owner moves an entry instead of copying it. Two rail entries for one
/// aggregate that answer the same question are copies that drift apart. What differs by audience is which actions
/// the page offers. <c>PermissionView</c> already decides that per action, not the module the page sits in.
/// </para>
/// </remarks>
public static class EntityTypes
{
    // ── Workspace: the developer's software ──

    public static readonly EntityType BusinessDomains = new(
        PortalModule.Workspace, "Catalog", "Business domains", "Business domain", LembosIcons.BusinessDomain, LembosIcons.Solid.BusinessDomain,
        "business-domains", "business-domain", PermissionNames.CatalogDomainsRead,
        "The hierarchy every software system hangs from.", Color.Info);

    public static readonly EntityType SoftwareSystems = new(
        PortalModule.Workspace, "Catalog", "Software systems", "Software system", LembosIcons.SoftwareSystem, LembosIcons.Solid.SoftwareSystem,
        "software-systems", "software-system", PermissionNames.CatalogSystemsRead,
        "The grouping every other module references.", Color.Error);

    public static readonly EntityType Components = new(
        PortalModule.Workspace, "Catalog", "Components", "Component", LembosIcons.Component, LembosIcons.Solid.Component, "components", "component",
        PermissionNames.CatalogComponentsRead,
        "Deployable units of software, and the blueprint each is built from.", Color.Primary);

    public static readonly EntityType Apis = new(
        PortalModule.Workspace, "Catalog", "APIs", "API", LembosIcons.Api, LembosIcons.Solid.Api, "apis", "api",
        PermissionNames.CatalogApisRead,
        "Versioned contracts, and what a consumer agreed to.", Color.Success);

    public static readonly EntityType Resources = new(
        PortalModule.Workspace, "Catalog", "Resources", "Resource", LembosIcons.Resource, LembosIcons.Solid.Resource, "resources", "resource",
        PermissionNames.CatalogResourcesRead,
        "Like components, minus the artifact — a database, a queue, a bucket.", Color.Warning);

    // Delivery, on the developer's side, in the order the work happens: the act of placing something, what
    // was promoted, and the runs that built what it needed. All three are started by whoever owns the
    // software, which is what puts them here rather than in the estate view.
    //
    // The environment they go into is not here. An environment is declared and versioned by the platform,
    // so it is browsed under Platform — see the remarks above. A developer reaches one from their own
    // component's pages rather than from this rail.
    //
    // Releases are not browsed at all: a release always belongs to a system, and you arrive at it from
    // there, never by opening a list of every release in the organisation and looking for yours. Runs have
    // no kind here for the same reason — each is a tab on the component, resource or environment it built.
    //
    // Not built, in Built's sense, although the screen exists: it is the system's releases tab, at the system's
    // address, so nothing can link to a release by its id alone.

    /// <summary>
    /// The documentation every team keeps beside its code, searched across the catalog (ADR021). Not an aggregate a
    /// person browses: a match opens its entity's Docs tab, so it has a list page and no page per match.
    /// </summary>
    public static readonly EntityType Documentation = new(
        PortalModule.Workspace, "Catalog", "Documentation", "Page", LembosIcons.Documentation, LembosIcons.Documentation,
        "documentation", "documentation", PermissionNames.CatalogComponentsRead,
        "Search the runbooks and design notes every team keeps beside its code.", Color.Default);

    public static readonly EntityType Releases = new(
        PortalModule.Workspace, "Delivery", "Releases", "Release", LembosIcons.Release, LembosIcons.Solid.Release,
        "releases", "release", PermissionNames.DeliveryReleasesRead,
        "What is promoted, and how far it has got.", Color.Success, Built: false, Browsable: false);

    // Component specs are deliberately absent, and it is the one omission worth explaining. A spec is reached
    // only through the component or resource it belongs to — one each — so nobody browses specs as a population;
    // it is a tab on its subject's own page. Listing it here would offer a rail entry whose only useful path is
    // straight back out through a filter.

    // ── Organization ──
    //
    // Three groups for three questions. People are the users and the teams they make up — what owns things and how
    // far reach goes. Machines are the principals nobody signs in as, kept apart so a key held by a pipeline is never
    // read as one more colleague. Access, last, is what acting here may mean for either.

    public static readonly EntityType Groups = new(
        PortalModule.Organization, "People", "Groups", "Group", LembosIcons.Group, LembosIcons.Solid.Group, "groups", "group",
        PermissionNames.OrganizationGroupsRead,
        "Hierarchical, and security-relevant: reach inherits downward.", Color.Secondary);

    public static readonly EntityType Users = new(
        PortalModule.Organization, "People", "Users", "User", LembosIcons.User, LembosIcons.Solid.User, "users", "user",
        PermissionNames.OrganizationUsersRead,
        "Everyone who can sign in, and the state of their account.", Color.Primary);

    public static readonly EntityType Roles = new(
        PortalModule.Organization, "Access", "Roles", "Role", LembosIcons.Role, LembosIcons.Solid.Role, "roles", "role",
        PermissionNames.OrganizationRolesRead,
        "Named permission sets, editable at runtime.", Color.Tertiary);

    public static readonly EntityType ServiceAccounts = new(
        PortalModule.Organization, "Machines", "Service accounts", "Service account", LembosIcons.ServiceAccount,
        LembosIcons.Solid.ServiceAccount, "service-accounts", "service-account",
        PermissionNames.OrganizationServiceAccountsRead,
        "The machines that act on the platform: what each may do, and where.", Color.Warning);

    // ── Platform: the estate everything runs on ──
    //
    // Opens on the drift view, because "what has gone wrong anywhere" is the question somebody arrives here
    // with — and it is the one delivery question that cannot be answered from a single component's page. The
    // building blocks that decide how work is built, where it may run and what is allowed follow it.

    public static readonly EntityType WorkloadInstances = new(
        PortalModule.Platform, "The estate", "Instances", "Instance", LembosIcons.WorkloadInstance,
        LembosIcons.Solid.WorkloadInstance, "instances", "workload-instance",
        // The schema gates this on runs:read rather than on workload-instances:read, so that is what is
        // declared here: a rail entry gated on a permission the query does not check offers a link that
        // answers "you may not view this", which is the one thing this field exists to prevent.
        PermissionNames.AutomationWorkflowsRead,
        "What is actually running, and how it differs from what was asked for.", Color.Warning);

    public static readonly EntityType Blueprints = new(
        PortalModule.Platform, "Building blocks", "Blueprints", "Blueprint", LembosIcons.Blueprint, LembosIcons.Solid.Blueprint, "blueprints", "blueprint",
        PermissionNames.InfrastructureBlueprintsRead,
        "What environments, components and resources are built from, in versions.", Color.Tertiary);

    public static readonly EntityType ExecutionTargets = new(
        PortalModule.Platform, "Building blocks", "Execution targets", "Execution target", LembosIcons.ExecutionTarget, LembosIcons.Solid.ExecutionTarget,
        "execution-targets", "execution-target", PermissionNames.InfrastructureExecutionTargetsRead,
        "Where work runs. Capabilities drive routing.", Color.Info);

    public static readonly EntityType PlacementRules = new(
        PortalModule.Platform, "Delivery", "Placement rules", "Placement rule", LembosIcons.ExecutionTargetRule,
        LembosIcons.Solid.ExecutionTargetRule, "placement-rules", "placement-rule", PermissionNames.DeliveryPlacementRulesRead,
        "Which workloads may go where, and on which slots at most. Most-specific match wins.", Color.Info);

    public static readonly EntityType Environments = new(
        PortalModule.Platform, "Delivery", "Environments", "Environment", LembosIcons.Environment,
        LembosIcons.Solid.Environment, "environments", "environment", PermissionNames.DeliveryEnvironmentsRead,
        "Environments, declared and versioned by the platform. Slots are the slots work lands in.",
        Color.Info);

    // An instance is reached through the environment that offers the slot, never browsed as a population,
    // so it is a tab on that environment's page rather than a rail entry — the same treatment versions get,
    // and for the same reason: it has no name of its own. "environment × slot" is its whole identity, so
    // there is nothing to browse and nothing to name a row by outside the environment.
    //
    // A front door here would answer "show me every environment instance in the organisation" when the
    // question anybody actually has is "how does *this* environment stand". Its screen is the environment's
    // slot panel, at the environment's address, so it is not built in Built's sense either.
    public static readonly EntityType EnvironmentInstances = new(
        PortalModule.Platform, "Delivery", "Environment instances", "Environment instance",
        LembosIcons.Slot, LembosIcons.Solid.Slot, "environment-instances", "environment-instance",
        PermissionNames.DeliveryEnvironmentInstancesRead,
        "How environments actually stand, and how they differ from what was published.", Color.Warning,
        Built: false, Browsable: false);

    public static readonly EntityType Artifacts = new(
        PortalModule.Platform, "Building blocks", "Artifacts", "Artifact", LembosIcons.Artifact, LembosIcons.Solid.Artifact,
        "artifacts", "artifact", PermissionNames.InfrastructureArtifactsRead,
        "What gets deployed, where it came from, and whether it is quarantined.", Color.Warning);

    public static readonly EntityType Policies = new(
        PortalModule.Platform, "Governance", "Policies", "Policy", LembosIcons.Policy, LembosIcons.Solid.Policy, "policies", "policy",
        PermissionNames.GovernancePoliciesRead,
        "Versioned rules. Undecided is not the same as denied.", Color.Tertiary);

    public static readonly EntityType AuditLog = new(
        PortalModule.Platform, "Governance", "Audit log", "Audit entry", LembosIcons.AuditLog, LembosIcons.Solid.AuditLog,
        "audit-log", "audit-log", PermissionNames.GovernanceAuditLogRead,
        "Who did what, to which thing, and when.", Color.Secondary);

    // Its own group rather than a building block: a credential is not something work is built from or runs on but
    // how the platform proves itself to everything outside it — git hosts and registries today, chat and the
    // directory as they arrive — so it sits apart from the execution targets it would otherwise be read beside.
    public static readonly EntityType Credentials = new(
        PortalModule.Platform, "Integrations", "Credentials", "Credential", LembosIcons.Credential,
        LembosIcons.Solid.Credential, "credentials", "credential", PermissionNames.InfrastructureCredentialsRead,
        "How the platform proves who it is to what is outside it, and what each may be used for.", Color.Warning);

    private static readonly EntityType[] AllTypes =
    [
        // Grouped contiguously, and in the order the rail shows them. Declared interleaved, the grouping
        // would silently reorder the list — the rail would be right and this would no longer read as what
        // it renders.
        BusinessDomains, SoftwareSystems, Components, Apis, Resources, Documentation, Releases,

        Blueprints, ExecutionTargets, Artifacts, PlacementRules, Environments, EnvironmentInstances, Policies, AuditLog,
        Credentials, WorkloadInstances,

        Groups, Users, ServiceAccounts, Roles
    ];

    public static IReadOnlyList<EntityType> All => AllTypes;

    /// <summary>Finds a kind by its route slug, for code that has only that string.</summary>
    public static EntityType? BySlug(string? slug) =>
        AllTypes.FirstOrDefault(kind => string.Equals(kind.Slug, slug, StringComparison.OrdinalIgnoreCase));

    /// <summary>The kind whose list page is at this path, such as <c>/workspace/apis</c>, or null.</summary>
    public static EntityType? ByListPath(string path) =>
        AllTypes.FirstOrDefault(kind =>
            string.Equals(kind.Href, path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The kinds a module browses, in rail order.
    /// </summary>
    /// <remarks>
    /// Browsable ones only. A release and an environment instance are reached through the system or environment
    /// they belong to, so they have routes but no rail entry (see <see cref="EntityType.Browsable"/>).
    /// <see cref="All"/> still holds them, because a link built to one needs its slug whether or not anybody
    /// browses the set.
    /// </remarks>
    public static IReadOnlyList<EntityType> In(PortalModule module) =>
        [.. AllTypes.Where(kind => kind.Module == module && kind.Browsable)];

    /// <summary>
    /// The same kinds, under their headings, in rail order.
    /// </summary>
    /// <remarks>
    /// Grouped by first appearance, not sorted, so that the headings keep the order in which the kinds are
    /// declared. That is the containment order the list is arranged in on purpose. An alphabetical sort of the
    /// group names would lose it.
    /// </remarks>
    public static IReadOnlyList<(string Group, IReadOnlyList<EntityType> Types)> GroupedIn(PortalModule module)
    {
        var grouped = new List<(string, List<EntityType>)>();

        foreach (var kind in In(module))
        {
            var existing = grouped.FindIndex(entry => entry.Item1 == kind.Group);

            if (existing < 0)
                grouped.Add((kind.Group, [kind]));
            else
                grouped[existing].Item2.Add(kind);
        }

        return [.. grouped.Select(entry => (entry.Item1, (IReadOnlyList<EntityType>)entry.Item2))];
    }

    /// <summary>
    /// Where a module's root should land: the outermost kind that has a screen.
    /// </summary>
    /// <remarks>
    /// Worked out, not named per module, so that a module whose outermost aggregate is not built yet still lands
    /// on a real page. A route that returns 404 looks like the application is broken, not like one page that is
    /// not built yet. No module needs the fallback today. It is kept because the next kind added before its screen
    /// is built will need it.
    /// </remarks>
    public static EntityType? DefaultFor(PortalModule module) =>
        AllTypes.FirstOrDefault(kind => kind.Module == module && kind is { Built: true, Browsable: true });
}
