using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Workflows.Inspection;

/// <summary>The part of HCL a module's interface is written in, read without evaluating anything.</summary>
/// <remarks>
/// Narrow on purpose (see ADR018). A variable's default must be a constant, and its type constraint is a call to one of
/// a few type functions, so both read without evaluation. Every other expression is kept only as the span it covers.
/// HashiCorp's own reader is a Go program with no published binaries, and adding a Go build to the toolchain would
/// cost more than this reader.
/// </remarks>
internal static class Hcl
{
    public sealed record Block(string Type, IReadOnlyList<string> Labels, Body Body);

    /// <summary>A body: attributes by name, and nested blocks in order.</summary>
    public sealed record Body(IReadOnlyDictionary<string, Expression> Attributes, IReadOnlyList<Block> Blocks);

    /// <summary>An expression, read only as far as a literal, a name, a call, a tuple or an object.</summary>
    public abstract record Expression;

    /// <summary>A string, a number, a bool or null, as JSON.</summary>
    public sealed record Literal(JsonNode? Value) : Expression;

    /// <summary>A bare name — <c>string</c>, <c>any</c>, a reference such as <c>var.region</c>.</summary>
    public sealed record Name(string Text) : Expression;

    public sealed record Call(string Function, IReadOnlyList<Expression> Arguments) : Expression;

    public sealed record Tuple(IReadOnlyList<Expression> Items) : Expression;

    public sealed record Object(IReadOnlyList<(string Key, Expression Value)> Members) : Expression;

    /// <summary>Anything else, such as an operator, an interpolation or a for expression.</summary>
    public sealed record Other : Expression;

    /// <summary>The top-level blocks of one file.</summary>
    public static IReadOnlyList<Block> Parse(string text) => new Parser(Lexer.Tokens(text)).ReadFile();

    /// <summary>Whether an expression is a constant (a literal, or a tuple or object of them), and its JSON.</summary>
    public static bool TryConstant(Expression expression, out JsonNode? value)
    {
        switch (expression)
        {
            case Literal literal:
                value = literal.Value?.DeepClone();
                return true;

            case Tuple tuple:
                var array = new JsonArray();
                foreach (var item in tuple.Items)
                {
                    if (!TryConstant(item, out var element))
                    {
                        value = null;
                        return false;
                    }

                    array.Add(element);
                }

                value = array;
                return true;

            case Object @object:
                var map = new JsonObject();
                foreach (var (key, member) in @object.Members)
                {
                    if (!TryConstant(member, out var element))
                    {
                        value = null;
                        return false;
                    }

                    map[key] = element;
                }

                value = map;
                return true;

            default:
                value = null;
                return false;
        }
    }

    // ── Reading ──

    private enum Kind
    {
        Identifier,
        String,
        Template,
        Number,
        Symbol,
        NewLine,
        End
    }

    private sealed record Token(Kind Kind, string Text, int Line);

    private static class Lexer
    {
        public static List<Token> Tokens(string text)
        {
            var tokens = new List<Token>();
            var line = 1;
            var i = 0;

            while (i < text.Length)
            {
                var c = text[i];

                if (c == '\n')
                {
                    tokens.Add(new Token(Kind.NewLine, "\n", line++));
                    i++;
                }
                else if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '#' || (c == '/' && Peek(text, i + 1) == '/'))
                {
                    while (i < text.Length && text[i] != '\n')
                        i++;
                }
                else if (c == '/' && Peek(text, i + 1) == '*')
                {
                    var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    var end = close < 0 ? text.Length : close + 2;
                    line += text[i..end].Count(character => character == '\n');
                    i = end;
                }
                else if (c == '"')
                {
                    var (value, interpolated, end) = QuotedString(text, i);
                    line += text[i..end].Count(character => character == '\n');
                    tokens.Add(new Token(interpolated ? Kind.Template : Kind.String, value, line));
                    i = end;
                }
                else if (c == '<' && Peek(text, i + 1) == '<')
                {
                    var (value, end) = Heredoc(text, i);
                    tokens.Add(new Token(value.Contains("${", StringComparison.Ordinal) ? Kind.Template : Kind.String, value, line));
                    line += text[i..end].Count(character => character == '\n');
                    i = end;
                }
                else if (char.IsDigit(c))
                {
                    var start = i;
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '.' or '_'
                           || (text[i] is '+' or '-' && text[i - 1] is 'e' or 'E')))
                    {
                        i++;
                    }

                    tokens.Add(new Token(Kind.Number, text[start..i], line));
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    var start = i;
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '-'))
                        i++;

                    tokens.Add(new Token(Kind.Identifier, text[start..i], line));
                }
                else
                {
                    // Two-character operators read as one, so `==` is never taken for an attribute's `=`.
                    var pair = i + 1 < text.Length ? text.Substring(i, 2) : string.Empty;

                    if (pair is "==" or "!=" or "<=" or ">=" or "&&" or "||" or "=>" or "..")
                    {
                        tokens.Add(new Token(Kind.Symbol, pair, line));
                        i += 2;
                    }
                    else
                    {
                        tokens.Add(new Token(Kind.Symbol, c.ToString(), line));
                        i++;
                    }
                }
            }

            tokens.Add(new Token(Kind.End, string.Empty, line));
            return tokens;
        }

        private static char Peek(string text, int index) => index < text.Length ? text[index] : '\0';

        /// <summary>A quoted string, its escapes applied, and whether it interpolates anything.</summary>
        private static (string Value, bool Interpolated, int End) QuotedString(string text, int start)
        {
            var value = new StringBuilder();
            var interpolated = false;
            var i = start + 1;

            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    value.Append(text[i + 1] switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        _ => text[i + 1]
                    });
                    i += 2;
                }
                else if (text[i] is '$' or '%' && Peek(text, i + 1) == text[i] && Peek(text, i + 2) == '{')
                {
                    // `$${` and `%%{` are a literal `${` and `%{`, not an interpolation.
                    value.Append(text[i]).Append('{');
                    i += 3;
                }
                else if (text[i] is '$' or '%' && Peek(text, i + 1) == '{')
                {
                    interpolated = true;
                    var depth = 0;
                    do
                    {
                        if (text[i] == '{')
                            depth++;
                        else if (text[i] == '}')
                            depth--;

                        value.Append(text[i]);
                        i++;
                    }
                    while (i < text.Length && depth > 0);
                }
                else
                {
                    value.Append(text[i]);
                    i++;
                }
            }

            return (value.ToString(), interpolated, Math.Min(i + 1, text.Length));
        }

        /// <summary>A heredoc to its closing line. The <c>&lt;&lt;-</c> form loses its common indent.</summary>
        private static (string Value, int End) Heredoc(string text, int start)
        {
            var i = start + 2;
            var indented = Peek(text, i) == '-';
            if (indented)
                i++;

            var markerStart = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                i++;

            var marker = text[markerStart..i];
            var bodyStart = text.IndexOf('\n', i) + 1;

            if (bodyStart <= 0 || marker.Length == 0)
                return (string.Empty, i);

            var lines = new List<string>();
            var cursor = bodyStart;

            while (cursor < text.Length)
            {
                var next = text.IndexOf('\n', cursor);
                var lineEnd = next < 0 ? text.Length : next;
                var content = text[cursor..lineEnd];

                if (content.Trim() == marker)
                {
                    cursor = lineEnd;
                    break;
                }

                lines.Add(content.TrimEnd('\r'));
                cursor = next < 0 ? text.Length : next + 1;
            }

            if (indented)
            {
                var indent = lines.Where(entry => entry.Trim().Length > 0)
                    .Select(entry => entry.Length - entry.TrimStart().Length)
                    .DefaultIfEmpty(0)
                    .Min();
                lines = [.. lines.Select(entry => entry.Length >= indent ? entry[indent..] : entry.TrimStart())];
            }

            return (string.Join('\n', lines), cursor);
        }
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _at;

        private Token Current => tokens[_at];

        public IReadOnlyList<Block> ReadFile()
        {
            var body = ReadBody(closing: null);
            return body.Blocks;
        }

        private Body ReadBody(string? closing)
        {
            var attributes = new Dictionary<string, Expression>(StringComparer.Ordinal);
            var blocks = new List<Block>();

            while (true)
            {
                SkipNewLines();

                if (Current.Kind == Kind.End || (closing is not null && Is(closing)))
                    break;

                if (Current.Kind is not (Kind.Identifier or Kind.String))
                {
                    _at++;
                    continue;
                }

                var name = Current.Text;
                _at++;

                if (Is("="))
                {
                    _at++;
                    attributes[name] = ReadExpression();
                    continue;
                }

                var labels = new List<string>();
                while (Current.Kind is Kind.String or Kind.Identifier)
                {
                    labels.Add(Current.Text);
                    _at++;
                }

                if (!Is("{"))
                    continue;

                _at++;
                var inner = ReadBody("}");

                if (Is("}"))
                    _at++;

                blocks.Add(new Block(name, labels, inner));
            }

            return new Body(attributes, blocks);
        }

        /// <summary>One expression to the end of its line; anything left on it makes an <see cref="Other"/>.</summary>
        private Expression ReadExpression()
        {
            var expression = ReadOperand();

            // Anything left on the line — an operator, a conditional, an index — makes it an expression nothing reads.
            if (!AtEndOfExpression())
            {
                SkipToEndOfExpression();
                return new Other();
            }

            return expression;
        }

        private Expression ReadOperand()
        {
            var token = Current;

            switch (token.Kind)
            {
                case Kind.String:
                    _at++;
                    return new Literal(JsonValue.Create(token.Text));

                case Kind.Template:
                    _at++;
                    return new Other();

                case Kind.Number:
                    _at++;
                    return double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                        ? new Literal(number % 1 == 0 && Math.Abs(number) < long.MaxValue
                            ? JsonValue.Create((long)number)
                            : JsonValue.Create(number))
                        : new Other();

                case Kind.Identifier when token.Text is "true" or "false":
                    _at++;
                    return new Literal(JsonValue.Create(token.Text == "true"));

                case Kind.Identifier when token.Text == "null":
                    _at++;
                    return new Literal(null);

                case Kind.Identifier:
                    _at++;

                    if (Is("("))
                    {
                        _at++;
                        var arguments = ReadList(")");
                        return new Call(token.Text, arguments);
                    }

                    var name = new StringBuilder(token.Text);
                    while (Is(".") && tokens[_at + 1].Kind == Kind.Identifier)
                    {
                        name.Append('.').Append(tokens[_at + 1].Text);
                        _at += 2;
                    }

                    return new Name(name.ToString());

                case Kind.Symbol when token.Text == "[":
                    _at++;
                    return IsForExpression() ? SkipBracket("]") : new Tuple(ReadList("]"));

                case Kind.Symbol when token.Text == "{":
                    _at++;
                    return IsForExpression() ? SkipBracket("}") : ReadObject();

                default:
                    SkipToEndOfExpression();
                    return new Other();
            }
        }

        private List<Expression> ReadList(string closing)
        {
            var items = new List<Expression>();

            while (true)
            {
                SkipNewLines();

                if (Is(closing) || Current.Kind == Kind.End)
                {
                    if (Is(closing))
                        _at++;

                    return items;
                }

                var item = ReadOperand();

                // An item with an operator after it is not a constant; it is kept as Other so the tuple is not one.
                if (!Is(",") && !Is(closing) && Current.Kind != Kind.NewLine)
                {
                    SkipItem(closing);
                    item = new Other();
                }

                items.Add(item);
                SkipNewLines();

                if (Is(","))
                    _at++;
            }
        }

        private Expression ReadObject()
        {
            var members = new List<(string, Expression)>();

            while (true)
            {
                SkipNewLines();

                if (Is("}") || Current.Kind == Kind.End)
                {
                    if (Is("}"))
                        _at++;

                    return new Object(members);
                }

                string? key = Current.Kind is Kind.Identifier or Kind.String ? Current.Text : null;

                if (key is null)
                {
                    SkipItem("}");
                    continue;
                }

                _at++;

                if (!Is("=") && !Is(":"))
                {
                    SkipItem("}");
                    continue;
                }

                _at++;
                var value = ReadOperand();

                if (!Is(",") && !Is("}") && Current.Kind != Kind.NewLine)
                {
                    SkipItem("}");
                    value = new Other();
                }

                members.Add((key, value));

                if (Is(","))
                    _at++;
            }
        }

        private bool IsForExpression()
        {
            var index = _at;
            while (tokens[index].Kind == Kind.NewLine)
                index++;

            return tokens[index] is { Kind: Kind.Identifier, Text: "for" };
        }

        private Other SkipBracket(string closing)
        {
            var opening = closing == "]" ? "[" : "{";
            var depth = 1;

            while (depth > 0 && Current.Kind != Kind.End)
            {
                if (Is(opening))
                    depth++;
                else if (Is(closing))
                    depth--;

                _at++;
            }

            return new Other();
        }

        /// <summary>Skips to the next item of a list or object, or its close, minding nested brackets.</summary>
        private void SkipItem(string closing)
        {
            var depth = 0;

            while (Current.Kind != Kind.End)
            {
                if (Current.Text is "(" or "[" or "{")
                {
                    depth++;
                }
                else if (Current.Text is ")" or "]" or "}")
                {
                    if (depth == 0)
                        return;

                    depth--;
                }
                else if (depth == 0 && (Is(",") || Current.Kind == Kind.NewLine))
                {
                    return;
                }

                _at++;
            }
        }

        private bool AtEndOfExpression() =>
            Current.Kind is Kind.NewLine or Kind.End || Is("}");

        private void SkipToEndOfExpression()
        {
            var depth = 0;

            while (Current.Kind != Kind.End)
            {
                if (Current.Text is "(" or "[" or "{")
                    depth++;
                else if (Current.Text is ")" or "]" or "}")
                {
                    if (depth == 0)
                        return;

                    depth--;
                }
                else if (depth == 0 && Current.Kind == Kind.NewLine)
                {
                    return;
                }

                _at++;
            }
        }

        private void SkipNewLines()
        {
            while (Current.Kind == Kind.NewLine)
                _at++;
        }

        private bool Is(string symbol) => Current.Kind == Kind.Symbol && Current.Text == symbol;
    }
}
