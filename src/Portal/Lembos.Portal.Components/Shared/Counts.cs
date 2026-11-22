using System.Globalization;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// A count as a heading or a chip shows it: the whole number up to 99, and above that "99+" with the whole number on
/// hover.
/// </summary>
/// <remarks>
/// A chip or a tab title has room for two digits. A long number makes it wider for a figure that nobody reads at a
/// glance. "99+" says "many", and the exact count is one hover away.
/// </remarks>
public static class Counts
{
    private const int Shown = 99;

    public static string Short(int count) =>
        count > Shown ? $"{Shown}+" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The whole number where <see cref="Short"/> cut it, for its tooltip. Null where it did not cut it.
    /// </summary>
    public static string? Whole(int count) =>
        count > Shown ? count.ToString("N0", CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// A label with its count, as a tab title shows it. Only the label where there is nothing to count.
    /// </summary>
    public static string Labelled(string label, int count) => count > 0 ? $"{label} ({Short(count)})" : label;
}
