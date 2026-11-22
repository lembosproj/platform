using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>A JSON document cut into the pieces its editor colours, to draw it so before the editor is built.</summary>
[TestClass]
public class JsonHighlightTests
{
    // Why: drawn before its editor, the document read in one colour, and the editor's colours arrived a moment later
    // over it. Each piece is the kind the editor's grammar makes it: a member's name apart from a string value.
    [TestMethod]
    public void EachPiece_IsTheKindTheEditorColoursIt()
    {
        var pieces = JsonHighlight.Of("""{ "size": "small", "count": -1.5e3, "on": true, "off": false, "none": null }""");

        string? KindOf(string text) => pieces.Single(piece => piece.Text == text).Kind;

        Assert.AreEqual(JsonHighlight.Name, KindOf("\"size\""));
        Assert.AreEqual(JsonHighlight.String, KindOf("\"small\""));
        Assert.AreEqual(JsonHighlight.Number, KindOf("-1.5e3"));
        Assert.AreEqual(JsonHighlight.Boolean, KindOf("true"));
        Assert.AreEqual(JsonHighlight.Boolean, KindOf("false"));
        Assert.AreEqual(JsonHighlight.Null, KindOf("null"));
    }

    // Why: what is drawn must be the document, every character in order, however unfinished it is; and a string still
    // being typed must not colour the lines after it.
    [TestMethod]
    public void ADocumentBeingWritten_IsKeptWhole_AndAnOpenStringEndsAtItsLine()
    {
        const string Unfinished = "{\n  \"name\": \"half\n  \"next\" : { \"a\\\"b\": nul }\n";

        var pieces = JsonHighlight.Of(Unfinished);

        Assert.AreEqual(Unfinished, string.Concat(pieces.Select(piece => piece.Text)));
        Assert.AreEqual(JsonHighlight.String, pieces.Single(piece => piece.Text == "\"half").Kind);
        Assert.AreEqual(JsonHighlight.Name, pieces.Single(piece => piece.Text == "\"next\"").Kind);
        Assert.AreEqual(JsonHighlight.Name, pieces.Single(piece => piece.Text == "\"a\\\"b\"").Kind);
        Assert.IsNull(pieces.Single(piece => piece.Text.Contains("nul", StringComparison.Ordinal) && piece.Kind is null).Kind);
    }
}
