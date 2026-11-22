using Bunit;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A type's kind as a builder card's head offers it: in the words of the level's tool.</summary>
[TestClass]
public class TypeBuilderTests : PortalTestContext
{
    // Why: a module's types are said in Terraform's words, and a kind the tool does not name — an integer read from an
    // older row, a union only JSON Schema says — still reads as what it is rather than as an empty select a save could
    // not keep.
    [TestMethod]
    public void AKind_ReadsInTheToolsWords_AndOneItDoesNotNameStillReads()
    {
        string Shown(string schema) =>
            Render<TypeKindSelect>(parameters => parameters
                    .Add(builder => builder.Type, SchemaTypeDraft.From(schema))
                    .Add(builder => builder.Kinds, SchemaTypeDraft.KindsFor(Tools.Terraform)))
                .Find("input[aria-label='Type']").GetAttribute("value") ?? string.Empty;

        Assert.AreEqual("bool", Shown("""{"type":"boolean"}"""));
        Assert.AreEqual("list", Shown("""{"type":"array","items":{"type":"string"}}"""));
        Assert.AreEqual("integer", Shown("""{"type":"integer"}"""));
        Assert.AreEqual("JSON Schema", Shown("""{"type":["string","integer"]}"""));
    }
}
