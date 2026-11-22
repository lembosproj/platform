using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Layout;

public partial class PortalNavigation : ComponentBase
{
    /// <summary>
    /// The permission that makes a module worth offering: the one that guards the page its entry actually lands on.
    /// </summary>
    /// <remarks>
    /// Read from the entity type that the module lands on, rather than keyed by module name, so the gate and the
    /// destination cannot disagree. Keyed by hand, they do disagree. A switch that matches modules by root needs a
    /// fallback, and one permission is the right fallback for at most one module. The other modules end up behind a
    /// permission that none of their pages use. That hides a whole module from someone who may read every entity in it.
    /// <para>
    /// A module with no built entity type yet has no landing page to gate, so its entry is not offered at all. That is
    /// the honest answer: the drawer is a list of places you can go.
    /// </para>
    /// <para>
    /// One permission per module rather than a capabilities type per module. A type that computes a set of booleans on
    /// first render and caches them can render the menu before the principal is resolved. That menu then stays hidden
    /// for the life of the circuit.
    /// </para>
    /// </remarks>
    private static string? ReadPermissionFor(PortalModule module) =>
        EntityTypes.DefaultFor(module)?.ReadPermission;
}
