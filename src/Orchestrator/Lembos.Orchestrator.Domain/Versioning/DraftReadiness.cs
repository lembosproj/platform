using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Versioning;

/// <summary>
/// The status of one section of a draft. Declared in order of severity, so the worst state of a section's items wins.
/// </summary>
public enum ReadinessStatus
{
    Ready,

    /// <summary>Allowed, and worth saying: publishing proceeds.</summary>
    Caution,

    /// <summary>
    /// Refused now, but clears without the author doing anything: a check the platform has not answered yet.
    /// </summary>
    Pending,

    /// <summary>Refused until the author changes something.</summary>
    Blocked
}

/// <param name="Section">What the item is about, as the version's section is titled.</param>
public sealed record ReadinessItem(string Section, ReadinessStatus Status, string Note);

/// <summary>
/// Whether a draft can be published, section by section. Publishing refuses on this reading, and every reader is shown
/// the same one (ADR017).
/// </summary>
/// <remarks>
/// <see cref="EnsurePublishable"/> refuses exactly when an item is <see cref="ReadinessStatus.Blocked"/> or
/// <see cref="ReadinessStatus.Pending"/>, so a band that says ready and a publish that refuses cannot both happen.
/// </remarks>
public sealed class DraftReadiness
{
    private readonly IReadOnlyList<ReadinessItem> _items;

    public DraftReadiness(IEnumerable<ReadinessItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
    }

    public IReadOnlyList<ReadinessItem> Items => _items;

    /// <summary>
    /// One item per section, in the order sections were first named: the worst state its items reach, and the notes
    /// of the items at that state. A ready note is dropped once something in its section is wrong.
    /// </summary>
    public IReadOnlyList<ReadinessItem> Sections =>
    [
        .. _items.GroupBy(item => item.Section, StringComparer.Ordinal).Select(section =>
        {
            var worst = section.Max(item => item.Status);
            return new ReadinessItem(section.Key, worst,
                string.Join(" ", section.Where(item => item.Status == worst).Select(item => item.Note)));
        })
    ];

    /// <summary>Whether anything prevents publishing, now or until a check answers.</summary>
    public bool Withholds => _items.Any(Withholding);

    /// <summary>
    /// The same reading with more items: what another aggregate, or the application, knows about a section.
    /// </summary>
    public DraftReadiness With(IEnumerable<ReadinessItem> items) => new([.. _items, .. items]);

    /// <summary>
    /// Refuses publishing while anything withholds it, and names every blocked item and then every pending one.
    /// </summary>
    /// <param name="describe">The draft as a refusal names it — "Version '1.2.0' of blueprint 'x'".</param>
    public void EnsurePublishable(string describe)
    {
        var withholding = _items.Where(Withholding).OrderByDescending(item => item.Status).ToList();

        if (withholding.Count == 0)
            return;

        throw new OrchestratorDomainException(withholding.Count == 1
            ? $"{describe} cannot be published yet. {withholding[0].Section}: {withholding[0].Note}"
            : $"{describe} cannot be published yet:"
              + Environment.NewLine
              + string.Join(Environment.NewLine, withholding.Select(item => $"  • {item.Section}: {item.Note}")));
    }

    private static bool Withholding(ReadinessItem item) =>
        item.Status is ReadinessStatus.Blocked or ReadinessStatus.Pending;
}
