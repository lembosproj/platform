using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A document editor before its editor is built, and when it cannot be.</summary>
[TestClass]
public class DocumentEditorTests : PortalTestContext
{
    private const string Document = "{\n  \"variable\": {}\n}\n";

    // Why: a text field ten rows tall in the page's font was drawn first, and the editor arrived over it a moment later,
    // taller and in another font. The document is drawn as the editor will draw it until the editor takes its place.
    [TestMethod]
    public void UntilItsEditorIsBuilt_TheDocumentIsDrawnAsTheEditorWillDrawIt()
    {
        // Given an editor still being built
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.Setup<bool>("createEditor", _ => true);

        // When
        var cut = Render<DocumentEditor>(parameters => parameters.Add(editor => editor.Value, Document));

        // Then: the empty line after the last break is drawn too, as the editor draws it.
        Assert.AreEqual(Document + "\n", cut.Find("pre.document-editor-waiting").TextContent);
        Assert.IsEmpty(cut.FindAll("textarea"));
        Assert.Contains("document-editor-building", cut.Find(".document-editor-body > div[id]").ClassName ?? string.Empty);
        Assert.AreEqual("\"variable\"", cut.Find("pre.document-editor-waiting .document-editor-name").TextContent);
    }

    // Why: an editor whose script did not load must not leave the document read only: the field stands in for it.
    [TestMethod]
    public void AnEditorThatCannotBeBuilt_LeavesTheFieldToWriteIn()
    {
        // Given
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.Setup<bool>("createEditor", _ => true).SetResult(false);

        // When
        var cut = Render<DocumentEditor>(parameters => parameters.Add(editor => editor.Value, Document));

        // Then
        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("textarea")));
        Assert.IsEmpty(cut.FindAll("pre.document-editor-waiting"));
    }
}
