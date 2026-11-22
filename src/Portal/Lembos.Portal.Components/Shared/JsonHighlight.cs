using System.Text;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// A JSON document cut into the pieces that its editor colours: a name, a string, a number, <c>true</c> or
/// <c>false</c>, and <c>null</c>. The document can then be drawn in the editor's colours before the editor is built
/// (DocumentEditor).
/// </summary>
/// <remarks>
/// Read one token at a time, as the editor's grammar reads it, and not parsed. A document that is being written is
/// often not JSON yet, and every character is kept, in order, whatever it holds. A string that is not closed on its
/// line ends there, as the editor's grammar ends it, so that it does not colour the rest of the document.
/// </remarks>
public static class JsonHighlight
{
    public const string Name = "name";
    public const string String = "string";
    public const string Number = "number";
    public const string Boolean = "bool";
    public const string Null = "null";

    /// <param name="Kind">One of the constants above, or null for text the editor draws in its text colour.</param>
    public readonly record struct Piece(string Text, string? Kind);

    public static IReadOnlyList<Piece> Of(string? json)
    {
        var pieces = new List<Piece>();

        if (string.IsNullOrEmpty(json))
            return pieces;

        var plain = new StringBuilder();
        var at = 0;

        while (at < json.Length)
        {
            var start = at;
            var kind = Read(json, ref at);

            if (kind is null)
            {
                plain.Append(json, start, at - start);
                continue;
            }

            if (plain.Length > 0)
            {
                pieces.Add(new Piece(plain.ToString(), null));
                plain.Clear();
            }

            pieces.Add(new Piece(json[start..at], kind));
        }

        if (plain.Length > 0)
            pieces.Add(new Piece(plain.ToString(), null));

        return pieces;
    }

    /// <summary>Reads one token from <paramref name="at"/> and moves past it.</summary>
    /// <returns>What kind of token it is, or null for a token that is drawn plain.</returns>
    private static string? Read(string json, ref int at)
    {
        var first = json[at];

        if (first == '"')
        {
            at++;

            while (at < json.Length && json[at] is not ('"' or '\n'))
                at += json[at] == '\\' && at + 1 < json.Length && json[at + 1] != '\n' ? 2 : 1;

            if (at < json.Length && json[at] == '"')
                at++;

            return IsName(json, at) ? Name : String;
        }

        if (first == '-' || char.IsAsciiDigit(first))
        {
            at++;

            while (at < json.Length && (char.IsAsciiDigit(json[at]) || json[at] is '.' or 'e' or 'E' or '+' or '-'))
                at++;

            return Number;
        }

        if (char.IsAsciiLetter(first))
        {
            var start = at;

            while (at < json.Length && char.IsAsciiLetterOrDigit(json[at]))
                at++;

            return json[start..at] switch
            {
                "true" or "false" => Boolean,
                "null" => Null,
                _ => null
            };
        }

        at++;
        return null;
    }

    /// <summary>
    /// Whether the string just read is a member's name. It is when the next character after the white space is a colon.
    /// </summary>
    private static bool IsName(string json, int at)
    {
        while (at < json.Length && char.IsWhiteSpace(json[at]))
            at++;

        return at < json.Length && json[at] == ':';
    }
}
