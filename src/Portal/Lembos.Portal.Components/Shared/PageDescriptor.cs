using Lembos.Components.Icons;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One of the Portal's top-level modules, with the label and icon it is shown under.
/// </summary>
/// <remarks>
/// Declared once rather than spelled at each page, because these strings appear in the navigation drawer, in every
/// breadcrumb trail and in each module's landing page. Spelled per page, they drift apart, and nobody notices. A
/// breadcrumb that says "Platform" beside a menu entry that says "Infrastructure" is not wrong enough for anyone to
/// report. But it is wrong enough to make the two look like different places.
/// <para>
/// <b>The modules are split by audience, not by bounded context.</b> <see cref="Workspace"/> is where a developer
/// works on software they own. <see cref="Platform"/> is where a platform engineer runs the estate that everyone
/// else's software runs on. The domain's own grouping (catalog, delivery, governance, infrastructure) is a different
/// split, and the modules do not copy it on purpose. Delivery alone appears in both modules, because "where is
/// <em>my</em> service running" and "what has drifted anywhere" are different questions about the same rows. The
/// reasoning is in ADR016.
/// </para>
/// <para>
/// The split is about what a module <em>browses</em>, not what it may reach. An entity page answers everything about
/// the thing in front of the reader: its spec, its configuration, where it is running, what was deployed. It does so
/// whichever module owns the population those facts come from, and it links to that module for the population
/// itself. A developer never has to visit Platform to find out about their own component.
/// </para>
/// <para>
/// <see cref="Workspace"/> is not the Catalog Module under another name. Catalog is one of the domain Modules that
/// Workspace draws from, which is why pages here check permissions that are still named <c>catalog:*</c>. Workspace
/// also holds most of Delivery. A component browsed here carries its spec, its configuration, its rollouts and its
/// running instances, and Catalog models none of these.
/// </para>
/// </remarks>
public sealed record PortalModule(string Label, string Icon, string Scene, string Root)
{
    /// <summary>The developer's side: software you own, and everything about it.</summary>
    public static readonly PortalModule Workspace =
        new("Workspace", LembosIcons.Workspace, SceneAt("workspace"), "workspace");

    /// <summary>The platform engineer's side: the estate everything else runs on.</summary>
    public static readonly PortalModule Platform =
        new("Platform", LembosIcons.Platform, SceneAt("platform"), "platform");

    public static readonly PortalModule Organization =
        new("Organization", LembosIcons.Organization, SceneAt("organization"), "organization");

    /// <summary>
    /// In reading order: your software, the estate it runs on, and the people who may touch either.
    /// </summary>
    public static IReadOnlyList<PortalModule> All => [Workspace, Platform, Organization];

    /// <summary>
    /// The painting in the corner of the module's kinds: one piece of a single shore, from the shipyard (Workspace) to
    /// the quay (Platform) to the ship at sea (Organization), so the three read as one journey in the rail's order.
    /// </summary>
    private static string SceneAt(string root) => $"_content/Lembos.Portal.Components/images/modules/{root}.jpg";
}

/// <summary>
/// What a page is, in the terms its breadcrumb trail is built from.
/// </summary>
/// <param name="Module">Which of the three modules it belongs to.</param>
/// <param name="Type">The aggregate in the plural, as a person would say it: "Components", "Users".</param>
/// <param name="TypeIcon">The icon that aggregate is shown under, everywhere.</param>
/// <param name="TypeSlug">Its path segment under the module root, as in <c>catalog/{slug}</c>.</param>
/// <param name="EntityName">
/// The thing being looked at on a detail page. Null on a list page. Also null on a detail page until its data
/// arrives. That is why <c>LembosPageBase.RefreshBreadcrumbs</c> exists: the trail is set on initialise so the header
/// is never empty, and set again once the name is known.
/// </param>
/// <param name="EntityHref">
/// Where the entity segment points, on a page that sits <i>under</i> an entity rather than being it.
/// Null on the entity's own page, where the segment names where the reader already is.
/// </param>
/// <param name="Leaf">
/// The last segment, for a sub-page of an entity, such as "New version". When it is present, the entity is no longer
/// the end of the trail but a step along it.
/// </param>
/// <remarks>
/// One record rather than a helper per module. With helpers that differ only in the module constant they capture,
/// every new module adds two more. A page could then pick the wrong pair and produce a trail that navigates somewhere
/// it does not belong. Here the module and the kind arrive together or not at all.
/// </remarks>
public sealed record PageDescriptor(
    PortalModule Module,
    string Type,
    string TypeIcon,
    string TypeSlug,
    string? EntityName = null,
    string? EntityHref = null,
    string? Leaf = null)
{
    /// <summary>The list page for this kind. The middle segment of the trail points to it.</summary>
    public string TypeHref => $"/{Module.Root}/{TypeSlug}";

    /// <summary>
    /// The trail: module, kind, and the entity when there is one.
    /// </summary>
    /// <remarks>
    /// The module is never a link. Each module does have a landing page. But a breadcrumb that navigates away from the
    /// thing you are reading to a page one level up is only a back button with a label, and the drawer already offers
    /// it. The kind is a link only on a detail page, where going up means something.
    /// </remarks>
    public BreadcrumbItem[] ToBreadcrumbs()
    {
        if (EntityName is not { Length: > 0 } entity)
        {
            return
            [
                new BreadcrumbItem(Module.Label, href: null, disabled: true, icon: Module.Icon),
                new BreadcrumbItem(Type, href: TypeHref, disabled: true, icon: TypeIcon)
            ];
        }

        // A page under an entity: the entity becomes the way back to itself and the leaf says where the
        // reader is. Without this a builder's trail ended on the entity's name — which reads as the
        // entity's own page, and offered no way back to it short of the browser's history.
        if (Leaf is { Length: > 0 } leaf)
        {
            return
            [
                new BreadcrumbItem(Module.Label, href: null, disabled: true, icon: Module.Icon),
                new BreadcrumbItem(Type, href: TypeHref, icon: TypeIcon),
                new BreadcrumbItem(entity, href: EntityHref, disabled: EntityHref is null),
                new BreadcrumbItem(leaf, href: null, disabled: true)
            ];
        }

        return
        [
            new BreadcrumbItem(Module.Label, href: null, disabled: true, icon: Module.Icon),
            new BreadcrumbItem(Type, href: TypeHref, icon: TypeIcon),
            new BreadcrumbItem(entity, href: null, disabled: true)
        ];
    }
}
