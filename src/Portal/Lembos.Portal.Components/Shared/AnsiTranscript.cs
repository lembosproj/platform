using System.Text;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One run of text carrying one style, as a terminal would have drawn it.
/// </summary>
/// <param name="Colour">
/// One of the eight ANSI colours or their bright forms, or null for the terminal's default. It is not a CSS colour,
/// because the palette belongs to whatever renders it, and the same transcript is read in light and dark.
/// </param>
public sealed record AnsiSegment(string Text, AnsiColour? Colour, bool Bold, bool Faint, bool Underline);

/// <summary>
/// The colours an SGR sequence can name.
/// </summary>
/// <remarks>
/// Only the sixteen-colour set. Terraform, Helm and kubectl all draw with it. The 256-colour and 24-bit forms are read
/// and ignored, not rendered. A tool that used them would lose its colour instead of showing its escape codes, which is
/// the better result.
/// </remarks>
public enum AnsiColour
{
    Black, Red, Green, Yellow, Blue, Magenta, Cyan, White,
    BrightBlack, BrightRed, BrightGreen, BrightYellow, BrightBlue, BrightMagenta, BrightCyan, BrightWhite
}

/// <summary>
/// Reads a tool's own colours out of its output.
/// </summary>
/// <remarks>
/// <b>The colours are the tool's, not the platform's.</b> Terraform writes SGR escapes whether or not it is attached
/// to a terminal. Only <c>-no-color</c> stops them, so the worker does not pass it for the commands it streams. So a
/// green <c>+</c> in the Portal is the green that Terraform chose, for the same reason. It is not a second opinion that
/// this codebase formed by matching line prefixes.
/// <para>
/// Matching line prefixes was tried, and it is worse in a way that shows up later rather than now. A heuristic is a
/// guess about a grammar that the tool is free to change, and someone has to extend it by hand for every tool added
/// after it. Helm is the next one, and its output looks nothing like a plan.
/// </para>
/// <para>
/// The Aspire dashboard's console-log viewer takes the same approach (parse SGR, carry the style across lines, write a
/// span per run) for the same reason: a log pane that renders escapes as text is harder to read than one that renders
/// no colour at all.
/// </para>
/// <para>
/// Only SGR (<c>ESC[…m</c>) is interpreted. Cursor movement, erase and the other sequences are removed. They mean
/// things a scrollback pane cannot do, and a spinner that rewrites its own line would otherwise fill a page with them.
/// </para>
/// </remarks>
public static class AnsiTranscript
{
    private const char Escape = '\u001b';

    /// <summary>The style in force, which persists across lines until something resets it.</summary>
    private readonly record struct Style(AnsiColour? Colour, bool Bold, bool Faint, bool Underline)
    {
        public static readonly Style Default = new(null, false, false, false);
    }

    /// <summary>
    /// Splits a transcript into lines of styled runs.
    /// </summary>
    /// <param name="text"></param>
    /// <param name="limit">
    /// How many lines to keep. A landing-zone apply writes tens of thousands of lines, and a browser asked to hold a
    /// span for each of them stops responding. The <em>end</em> is kept, because a failure explains itself at the
    /// bottom. The whole transcript is on the run's step for anyone who needs it.
    /// </param>
    /// <remarks>
    /// The whole text is parsed even when most of it is dropped, because everything before the cut decides the style
    /// at the cut. Starting halfway would render the first kept line in whatever colour the parser started with.
    /// </remarks>
    public static IReadOnlyList<IReadOnlyList<AnsiSegment>> Read(string? text, int limit = 2000)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var lines = new List<IReadOnlyList<AnsiSegment>>();
        var current = new List<AnsiSegment>();
        var run = new StringBuilder();
        var style = Style.Default;
        var index = 0;

        void Flush()
        {
            if (run.Length == 0)
                return;

            current.Add(new AnsiSegment(run.ToString(), style.Colour, style.Bold, style.Faint, style.Underline));
            run.Clear();
        }

        while (index < text.Length)
        {
            var character = text[index];

            if (character == Escape && index + 1 < text.Length && text[index + 1] == '[')
            {
                // A CSI sequence: ESC [ parameters, then a final byte in @–~ saying what it is. `m` is the
                // only one a scrollback pane can act on.
                var end = index + 2;

                while (end < text.Length && !char.IsBetween(text[end], '@', '~'))
                    end++;

                if (end >= text.Length)
                {
                    // Cut off by the end of the text — a chunk boundary landed inside a sequence. Kept as
                    // written rather than dropped, because the rest arrives next and half of it is worse.
                    run.Append(text.AsSpan(index));
                    break;
                }

                if (text[end] == 'm')
                {
                    Flush();
                    style = Apply(style, text.AsSpan(index + 2, end - index - 2));
                }

                index = end + 1;
                continue;
            }

            if (character == '\n')
            {
                Flush();
                lines.Add(current);
                current = [];
                index++;
                continue;
            }

            // A carriage return is how a progress line redraws itself. There is nothing to redraw here, and
            // rendering it leaves a stray glyph.
            if (character != '\r')
                run.Append(character);

            index++;
        }

        Flush();

        if (current.Count > 0)
            lines.Add(current);

        return lines.Count <= limit ? lines : lines[^limit..];
    }

    /// <summary>Whether <see cref="Read"/> would drop anything off the front.</summary>
    public static bool WasTruncated(string? text, int limit = 2000) =>
        !string.IsNullOrEmpty(text) && text.AsSpan().Count('\n') >= limit;

    /// <summary>
    /// The plain text, with every escape removed.
    /// </summary>
    /// <remarks>
    /// For the places that store or show a transcript as text instead of rendering it: a failure reason in a column,
    /// an excerpt in a log line. Shown as text, an escape appears in the middle of every line.
    /// </remarks>
    public static string Strip(string? text) =>
        text is null
            ? string.Empty
            : string.Join(
                '\n',
                Read(text, int.MaxValue)
                    .Select(line => string.Concat(line.Select(segment => segment.Text))));

    /// <summary>
    /// Applies one SGR sequence's parameters.
    /// </summary>
    /// <remarks>
    /// An empty parameter list is a reset. <c>ESC[m</c> means <c>ESC[0m</c>, and Terraform writes it.
    /// </remarks>
    private static Style Apply(Style style, ReadOnlySpan<char> parameters)
    {
        if (parameters.IsEmpty)
            return Style.Default;

        var codes = new List<int>();

        foreach (var range in parameters.Split(';'))
        {
            var slice = parameters[range];

            // An omitted parameter means zero, which is how `ESC[;32m` is written. Anything unparseable is
            // carried as a code that matches nothing rather than skipped, so it cannot shift the ones after
            // it out of position.
            codes.Add(slice.IsEmpty ? 0 : int.TryParse(slice, out var value) ? value : -1);
        }

        for (var index = 0; index < codes.Count; index++)
        {
            switch (codes[index])
            {
                case 0: style = Style.Default; break;
                case 1: style = style with { Bold = true }; break;
                case 2: style = style with { Faint = true }; break;
                case 4: style = style with { Underline = true }; break;
                case 21 or 22: style = style with { Bold = false, Faint = false }; break;
                case 24: style = style with { Underline = false }; break;
                case 39: style = style with { Colour = null }; break;
                case >= 30 and <= 37: style = style with { Colour = (AnsiColour)(codes[index] - 30) }; break;
                case >= 90 and <= 97: style = style with { Colour = (AnsiColour)(codes[index] - 90 + 8) }; break;

                // Extended colour. Its own parameters are consumed so they are not read as codes: `38;5;46`
                // would otherwise set colour 5 and then bright-something.
                case 38 or 48:
                    index += Extended(codes, index);
                    break;

                // Backgrounds are parsed and dropped. A transcript pane has one background, chosen by the
                // page — honouring the tool's would put its idea of a surface inside the theme's.
                case (>= 40 and <= 49) or (>= 100 and <= 107):
                    break;
            }
        }

        return style;
    }

    /// <summary>How many parameters an extended-colour code carries after itself.</summary>
    private static int Extended(List<int> codes, int index)
    {
        if (index + 1 >= codes.Count)
            return 0;

        return codes[index + 1] switch
        {
            5 => 2,  // 5;n — one of 256
            2 => 4,  // 2;r;g;b
            _ => 0
        };
    }
}
