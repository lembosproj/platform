using System.Reflection;
using System.Text.RegularExpressions;
using Lembos.Components.Icons;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The glyphs Lembos.Components copied from Phosphor, held to Phosphor's own SVGs.
/// </summary>
/// <remarks>
/// The SVGs sit beside this test, one folder per weight, and are copied to its output and nowhere that ships, so
/// this is the only place a copy can be compared with its source. A failure prints the constant as it should now
/// read, which is also how an icon is added or upgraded: drop Phosphor's file in, run this, paste.
/// </remarks>
[TestClass]
public partial class PhosphorGlyphsTests
{
    private static readonly string Sources = Path.Combine(AppContext.BaseDirectory, "Phosphor");

    // Why: a hand-edited or half-pasted path still compiles and still renders — as a slightly wrong shape
    // that nobody notices until two screens disagree about what a cube looks like.
    [TestMethod]
    [DataRow(typeof(PhosphorGlyphs.Regular), "regular")]
    [DataRow(typeof(PhosphorGlyphs.Duotone), "duotone")]
    [DataRow(typeof(PhosphorGlyphs.Fill), "fill")]
    public void EveryGlyphMatchesItsSource(Type copies, string weight)
    {
        // Given
        var glyphs = ConstantsOf(copies);

        // When
        var drifted = glyphs
            .Select(glyph => (glyph.Name, Copy: glyph.Value, Source: SourceOf(weight, glyph.Name)))
            .Where(glyph => glyph.Copy != glyph.Source)
            .Select(glyph => glyph.Source is null
                ? $"{copies.Name}.{glyph.Name}: no {KebabCase(glyph.Name)}.svg under Phosphor/{weight}"
                : $"public const string {glyph.Name} =\n    \"\"\"{glyph.Source}\"\"\";")
            .ToList();

        // Then
        Assert.IsNotEmpty(glyphs);
        Assert.IsEmpty(drifted, $"PhosphorGlyphs.{copies.Name} differs from its source:\n\n" + string.Join("\n\n", drifted));
    }

    // Why: the point of copying was to stop shipping glyphs nothing draws. One left behind after its last
    // concept changes icon is harmless alone, and is how the file grows back into a package.
    [TestMethod]
    public void EveryGlyphIsDrawnBySomeConcept()
    {
        // Given
        // A concept may wrap a glyph (Progress.Running turns its ring), so a glyph counts when a concept
        // contains it.
        var drawn = StaticStringsOf(typeof(LembosIcons)).ToList();

        // When
        var unused = new[] { typeof(PhosphorGlyphs.Regular), typeof(PhosphorGlyphs.Duotone), typeof(PhosphorGlyphs.Fill) }
            .SelectMany(weight => ConstantsOf(weight)
                .Where(glyph => !drawn.Any(concept =>
                    concept.Contains(glyph.Value, StringComparison.Ordinal)))
                .Select(glyph => $"{weight.Name}.{glyph.Name}"))
            .ToList();

        // Then
        Assert.IsEmpty(unused, "Glyphs no LembosIcons concept uses: " + string.Join(", ", unused));
    }

    private static IReadOnlyList<(string Name, string Value)> ConstantsOf(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (field.Name, (string)field.GetRawConstantValue()!))
            .ToList();

    /// <summary>The file's paths, scaled from Phosphor's 256-unit grid onto MudIcon's 24.</summary>
    private static string? SourceOf(string weight, string name)
    {
        var file = Path.Combine(Sources, weight, KebabCase(name) + ".svg");
        if (!File.Exists(file))
        {
            return null;
        }

        var inner = SvgElement().Replace(File.ReadAllText(file).Trim(), string.Empty);
        return $"""<g transform="scale(0.09375)">{inner}</g>""";
    }

    private static string KebabCase(string name) => UpperCase().Replace(name, "-$0").TrimStart('-').ToLowerInvariant();

    private static IEnumerable<string> StaticStringsOf(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(string))
            .Select(field => (string)field.GetValue(null)!)
            .Concat(type.GetNestedTypes().SelectMany(StaticStringsOf));

    [GeneratedRegex("^<svg[^>]*>|</svg>$")]
    private static partial Regex SvgElement();

    [GeneratedRegex("[A-Z]")]
    private static partial Regex UpperCase();
}
