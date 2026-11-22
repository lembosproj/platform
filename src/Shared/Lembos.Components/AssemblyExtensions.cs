using System.Reflection;

namespace Lembos.Components;

/// <summary>
/// The running build's version, in a form fit to show somebody.
/// </summary>
public static class AssemblyExtensions
{
    /// <remarks>
    /// The informational version comes first, because it carries the preview or release suffix that tells two builds
    /// apart. It is stamped as the package version, a '+' and the commit hash, for example
    /// <c>1.0.0-preview.2.23604.7+e7762a46d31842884a0bc72c92e07ba700c99bf5</c>. The hash is cut, because it tells a
    /// reader nothing they can act on and takes the width of the drawer.
    /// </remarks>
    public static string GetDisplayVersion(this Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (version is not null)
        {
            var plusIndex = version.IndexOf('+');

            return plusIndex > 0 ? version[..plusIndex] : version;
        }

        // The file version is the CI build number, and the assembly version the stable product version —
        // less specific than the above, but either beats showing nothing.
        version = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                  ?? assembly.GetCustomAttribute<AssemblyVersionAttribute>()?.Version;

        return version ?? string.Empty;
    }
}
