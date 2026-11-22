using Bunit;
using Lembos.Portal.Components.Shared.Schema;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Tests.Rendering;

[TestClass]
public class MapAnswersTests : PortalTestContext
{
    private static readonly JsonSchemaNode Binding = JsonSchemaNode.Parse(
        """{"type":"object","properties":{"endpoint":{"type":"string"},"url":{"type":"string"},"secretRef":{"type":"string"}}}""");

    // Why: an entry that is an object was one answer — a value or a secret — so a binding's endpoint could not be read
    // from the resource it binds. Each field now chooses its own answer, a dependency's output among them.
    [TestMethod]
    public void AnObjectEntry_OffersEachField_ItsOwnAnswer_ADependencysOutputAmongThem()
    {
        var entry = new MapEntry { Key = "cartDb", Answer = new Answer() };
        var cartDb = new AnswerTarget($"resource:{Guid.CreateVersion7()}", "checkout/cart-db",
            [new AnswerOutput("endpoint", """{"type":"string"}"""), new AnswerOutput("url", """{"type":"string"}""")], []);

        var cut = Render<MapAnswers>(parameters => parameters
            .Add(map => map.Entries, [entry])
            .Add(map => map.ValueSchema, Binding)
            .Add(map => map.Targets, [cartDb]));

        Assert.AreSequenceEqual(
            ["endpoint", "url", "secretRef"],
            [.. cut.FindAll(".answers-name code").Select(name => name.TextContent)]);
        Assert.IsNotNull(cut.Find("[aria-label='How cartDb is answered']"));
        Assert.Contains("Fields", cut.Markup);

        entry.Members["endpoint"] = new Answer { Mode = Answer.Dependency, Target = cartDb.Key, Output = "endpoint" };
        cut.Render();

        Assert.IsNotNull(cut.Find("[aria-label='Dependency endpoint reads']"));
    }
}
