using System.Globalization;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>How far a row of a contract tree is indented: 1.25rem for each level, written as CSS.</summary>
/// <remarks>
/// Formatted with the invariant culture. An interpolated <see cref="double"/> follows the server's culture. A culture
/// with a decimal comma writes <c>padding-left:2,75rem</c>. That is invalid CSS, so the browser drops it, and every
/// member row then lines up with its parent's column.
/// </remarks>
public static class TreeIndent
{
    private const double PerLevel = 1.25;

    /// <param name="extra">Extra indent, in rem, such as the width of a toggle for a row that has no toggle.</param>
    public static string Of(int depth, double extra = 0) =>
        $"padding-left:{(depth * PerLevel + extra).ToString("0.##", CultureInfo.InvariantCulture)}rem";
}
