namespace Lembos.Portal.Components.Shared;

/// <summary>How a <see cref="ListPanel"/> shares the height of its tab with the other lists in the tab.</summary>
public enum ListSizing
{
    /// <summary>
    /// Takes the height that the lists above it leave, and scrolls if its rows need more. For a tab that is one list.
    /// </summary>
    Fill,

    /// <summary>As tall as its rows, and no taller. For a short list, or one with nothing in it.</summary>
    Content,

    /// <summary>
    /// As tall as its rows while they fit, and scrolls once they do not. For a long list above a short one.
    /// </summary>
    Bounded,

    /// <summary>
    /// At least as tall as its rows, and also takes the height left beneath them. For a short list under a long one.
    /// </summary>
    Rest,

    /// <summary>An equal share of the tab, and scrolls within it. For one of several long lists.</summary>
    Share
}

public static class ListSizings
{
    /// <summary>A list with more rows than this is long enough to be given half a tab.</summary>
    private const int Many = 5;

    /// <summary>
    /// How two lists stacked in one tab share it. Each is as tall as its rows, the second sits straight under the
    /// first, and the second also takes what is left below it. Each list gets half the tab only when both are long.
    /// </summary>
    /// <remarks>
    /// With halves, or with a list that grows to fill, a short list or an empty state sat in the middle of the tab and
    /// the other list was pushed to the bottom. The space between them looked as if the page had lost something.
    /// </remarks>
    public static (ListSizing First, ListSizing Second) Stacked(int first, int second) =>
        (first > Many, second > Many) switch
        {
            (true, true) => (ListSizing.Share, ListSizing.Share),
            (true, false) => (ListSizing.Bounded, ListSizing.Rest),
            _ => (ListSizing.Content, ListSizing.Fill)
        };
}
