using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Reading a tool's own colours out of its output.
/// </summary>
/// <remarks>
/// The fixtures below are real Terraform output, captured from a piped run — which is the point they exist
/// to make. Terraform emits SGR escapes whether or not it is attached to a terminal, so the platform's runs
/// carry them, and a viewer that rendered them as text would put <c>ESC[32m</c> in the middle of every
/// line of every plan.
/// <para>
/// This replaced a classifier that guessed at the meaning of a line from its prefix. The guess worked for
/// Terraform's plan grammar and for nothing else; this works for anything that draws with SGR, which is
/// what the Helm executor will need next.
/// </para>
/// </remarks>
[TestClass]
public class AnsiTranscriptTests
{
    private const char Escape = '\u001b';

    /// <summary>
    /// Six lines of a real <c>terraform plan</c>, escapes and all.
    /// </summary>
    /// <remarks>
    /// Pasted rather than generated: the value of a fixture like this is that it is what the tool actually
    /// printed, including the redundant resets Terraform emits after every marker.
    /// </remarks>
    private static string Plan =>
        $"{Escape}[1m  # null_resource.a{Escape}[0m will be created\n"
        + $"{Escape}[0m  {Escape}[32m+{Escape}[0m{Escape}[0m resource \"null_resource\" \"a\" {{\n"
        + $"      {Escape}[32m+{Escape}[0m{Escape}[0m id = (known after apply)\n"
        + "    }\n"
        + $"{Escape}[1mPlan:{Escape}[0m 1 to add, 0 to change, 0 to destroy.\n";

    private static IReadOnlyList<AnsiSegment> LineOf(string text, int index) =>
        AnsiTranscript.Read(text)[index];

    // Why: this is the whole thing. A `+` Terraform drew in green has to arrive green, and the text around
    // it has to arrive without the escapes that made it so.
    [TestMethod]
    public void AColouredMarkerKeepsItsColourAndLosesItsEscapes()
    {
        // Given / When
        var line = LineOf(Plan, 1);

        // Then
        Assert.AreEqual(
            "  + resource \"null_resource\" \"a\" {",
            string.Concat(line.Select(segment => segment.Text)));

        var marker = line.Single(segment => segment.Text == "+");

        Assert.AreEqual(AnsiColour.Green, marker.Colour);
        Assert.IsTrue(line.Where(segment => segment.Text != "+").All(segment => segment.Colour is null));
    }

    // Why: Terraform emphasises the two lines a reader looks for — the resource address and the summary —
    // with bold rather than with colour, so a parser that read only colour would flatten both.
    [TestMethod]
    public void BoldSurvivesAsItsOwnAttribute()
    {
        // Given / When
        var address = LineOf(Plan, 0);
        var summary = LineOf(Plan, 4);

        // Then
        Assert.IsTrue(address.Single(segment => segment.Text.Contains("null_resource.a")).Bold);
        Assert.IsTrue(summary.Single(segment => segment.Text == "Plan:").Bold);

        // And the text after the reset is not.
        Assert.IsFalse(summary.Single(segment => segment.Text.Contains("1 to add")).Bold);
    }

    // Why: a style set on one line and reset on the next is ordinary, and a parser that started each line
    // fresh would drop the colour from every multi-line block a tool draws.
    [TestMethod]
    public void AStyleCarriesAcrossALineBreakUntilItIsReset()
    {
        // Given
        var text = $"{Escape}[31mfirst\nsecond{Escape}[0m\nthird\n";

        // When
        var lines = AnsiTranscript.Read(text);

        // Then
        Assert.AreEqual(AnsiColour.Red, lines[0].Single().Colour);
        Assert.AreEqual(AnsiColour.Red, lines[1].Single().Colour);
        Assert.IsNull(lines[2].Single().Colour);
    }

    // Why: an extended-colour code carries its own parameters, and a parser that read them as codes would
    // set a colour nobody asked for — `38;5;46` would apply 5 (faint) and then 46.
    [TestMethod]
    public void ExtendedColourIsConsumedRatherThanMisread()
    {
        // Given / When
        var truecolour = LineOf($"{Escape}[38;2;255;0;0mred{Escape}[0m\n", 0).Single();
        var indexed = LineOf($"{Escape}[38;5;46;1mgreen{Escape}[0m\n", 0).Single();

        // Then
        Assert.IsFalse(truecolour.Faint, "A 24-bit colour's parameters were read as attributes.");

        // The bold after the extended colour still lands, which is what proves the parameters were skipped
        // by the right number rather than the rest of the sequence being abandoned.
        Assert.IsTrue(indexed.Bold);
    }

    // Why: chunks are cut by the relay at whatever length it batched, and a cut through an escape is the
    // one failure that corrupts the line rather than just losing a colour.
    [TestMethod]
    public void ASequenceCutOffAtTheEndIsKeptRatherThanSwallowed()
    {
        // Given / When
        var line = LineOf($"done {Escape}[3", 0);

        // Then
        Assert.AreEqual($"done {Escape}[3", string.Concat(line.Select(segment => segment.Text)));
    }

    // Why: a progress line redraws itself with a carriage return. There is nothing to redraw in a
    // scrollback pane, and rendering it leaves a stray glyph in the middle of the text.
    [TestMethod]
    public void CarriageReturnsAreDropped()
    {
        // Given / When
        var line = LineOf("30s elapsed\r", 0);

        // Then
        Assert.AreEqual("30s elapsed", line.Single().Text);
    }

    // Why: a failure reason goes in a column and is read as a sentence, not rendered as a transcript.
    [TestMethod]
    public void StripLeavesThePlainText()
    {
        // Given / When
        var stripped = AnsiTranscript.Strip(Plan);

        // Then
        Assert.DoesNotContain(Escape.ToString(), stripped);
        Assert.Contains("Plan: 1 to add, 0 to change, 0 to destroy.", stripped);
    }

    // Why: a landing-zone apply runs to tens of thousands of lines, and a browser asked to hold a span for
    // each of them stops responding. The end is what is kept, because a failure explains itself there.
    [TestMethod]
    public void ALongTranscriptIsCutFromTheFrontAndSaysSo()
    {
        // Given
        var transcript = string.Join('\n', Enumerable.Range(0, 500).Select(index => $"line {index}"));

        // When
        var lines = AnsiTranscript.Read(transcript, limit: 100);

        // Then
        Assert.HasCount(100, lines);
        Assert.AreEqual("line 499", lines[^1].Single().Text);
        Assert.IsTrue(AnsiTranscript.WasTruncated(transcript, limit: 100));
    }
}
