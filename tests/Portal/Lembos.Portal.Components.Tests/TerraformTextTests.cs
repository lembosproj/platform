using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Values written the way Terraform prints them in a plan, so a diff of two of them reads as Terraform's own output:
/// names aligned, maps and lists over several lines, nothing escaped that a reader would type plainly.
/// </summary>
[TestClass]
public sealed class TerraformTextTests
{
    // Why: a diff marks lines. One block written two ways — names unaligned, keys in another order — would mark lines
    // that did not change.
    [TestMethod]
    public void ABlock_IsSortedByName_WithItsEqualsSignsAligned()
    {
        var text = TerraformText.Block(
        [
            KeyValuePair.Create("tags", TerraformText.Value("""{"team":"a","cost-centre":"42"}""")),
            KeyValuePair.Create("acl", TerraformText.Value("\"private\""))
        ]);

        Assert.AreEqual(
            """
            acl  = "private"
            tags = {
              cost-centre = "42"
              team        = "a"
            }
            """.ReplaceLineEndings("\n"),
            text);
    }

    // Why: a list over several lines marks the one item that changed, where one line would mark the whole list.
    [TestMethod]
    public void AList_IsWrittenAnItemALine_AndAnEmptyOneAsBrackets()
    {
        Assert.AreEqual("[\n  \"a\",\n  \"b\",\n]", TerraformText.Value("""["a","b"]"""));
        Assert.AreEqual("[]", TerraformText.Value("[]"));
        Assert.AreEqual("null", TerraformText.Value((string?)null));
    }

    // Why: a key that is not an identifier is quoted, as Terraform quotes a map key; an accent in a value is shown as
    // typed, not escaped into a code nobody reads.
    [TestMethod]
    public void AKeyThatIsNoIdentifier_IsQuoted_AndAValueIsShownAsTyped()
    {
        Assert.AreEqual("{\n  \"lembos.dev/slot\" = \"café\"\n}", TerraformText.Value("""{"lembos.dev/slot":"café"}"""));
    }
}
