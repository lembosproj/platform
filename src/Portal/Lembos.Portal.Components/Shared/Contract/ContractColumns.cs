namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>
/// A contract table's column headings, as its head draws them and as its rows name their cells when stacked.
/// </summary>
/// <remarks>
/// Narrower than a tablet, the table is a block per row: the name and its type on the first line, then each value on a
/// line of its own, after its column's heading (`.contract-stack` in the shared stylesheet). Five columns fitted to a
/// phone left a value a few letters wide, and an expression broke at every letter. The stylesheet reads each heading
/// from a custom property set by position, so the head and the stacked rows say the same words from one list.
/// </remarks>
public static class ContractColumns
{
    public static string Labels(IReadOnlyList<string> headings) =>
        string.Concat(headings.Select((heading, index) => $"--contract-col-{index + 1}:\"{Escaped(heading)}\";"));

    private static string Escaped(string heading) => heading.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
