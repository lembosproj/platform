using System.Reflection;

namespace Lembos.Portal.WebApp;

/// <summary>
/// The assemblies the router scans for pages, beyond this host's own.
/// </summary>
/// <remarks>
/// A module missing here fails silently: its pages are 404, which looks like an unbuilt feature rather than a wiring
/// mistake. Each assembly is named by a type in it, so a rename is a compile error.
/// </remarks>
internal static class PortalModules
{
    public static IEnumerable<Assembly> Assemblies { get; } =
    [
        typeof(Lembos.Portal.Components.Authorization.PrincipalPermissions).Assembly
    ];
}
