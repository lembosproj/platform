namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One thing that can be picked from a set, in the shape both pickers render.
/// </summary>
/// <remarks>
/// Shared by <c>SwitchStrip</c> and <c>SwitchList</c>, so that a page can move a set from one to the other without
/// rewriting how it describes the options. Whether a set grows decides which of the two it wants: a few slots read
/// well in a row, and a year of build attempts does not.
/// </remarks>
/// <param name="Label">What it is called: a tag, a slot name, or what an attempt was building.</param>
/// <param name="Status">Its status as the domain spells it, for the chip. Null for no chip.</param>
/// <param name="Detail">
/// A short note worth reading without opening the option, such as "in force", "not built", or when an attempt ran.
/// Keep it short: it sits beside or under the label, in a control that the reader is scanning.
/// </param>
/// <param name="Notes">
/// What the thing says about itself, such as a version's description, for a table that has room for it.
/// </param>
/// <param name="Summary">
/// What a list says of it in one line, for a table that has room for it. For a version, this is when and by whom it
/// was published and where it is in use (<c>VersionLine</c>).
/// </param>
/// <param name="Stages">
/// The status of an attempt at each of its stages, as a row of small bars under it. This is how a release list shows
/// at a glance which stages went and which did not. Null for none.
/// </param>
public sealed record SwitchOption<TValue>(
    TValue Value,
    string Label,
    object? Status = null,
    string? Detail = null,
    IReadOnlyList<SwitchStage>? Stages = null,
    string? Notes = null,
    string? Summary = null);

/// <summary>
/// One stage of an attempt in a picker row: its name, and a tone (success, error, warning, info or quiet).
/// </summary>
public sealed record SwitchStage(string Label, string Tone);
