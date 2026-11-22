using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A chart's values written as YAML, so a diff of two of them marks only the values that differ and a reader sees them
/// as the chart takes them.
/// </summary>
[TestClass]
public sealed class YamlTextTests
{
    // Why: a diff marks lines. One mapping written in two orders would mark lines that did not change.
    [TestMethod]
    public void ABlock_IsSortedByName_ItsMapsIndentedUnderTheirNames()
    {
        var text = YamlText.Block(
        [
            KeyValuePair.Create("tags", (string?)"""{"team":"a","managed-by":"lembos"}"""),
            KeyValuePair.Create("replicas", (string?)"2"),
            KeyValuePair.Create("environment", (string?)"\"sandbox\"")
        ]);

        Assert.AreEqual(
            """
            environment: sandbox
            replicas: 2
            tags:
              managed-by: lembos
              team: a
            """.ReplaceLineEndings("\n"),
            text);
    }

    // Why: YAML reads a bare 16.4 as a number and a bare yes as true. A string that would read back as anything else is
    // quoted, or the diff would show a chart's values as something they are not.
    [TestMethod]
    public void AStringYamlWouldReadAsSomethingElse_IsQuoted()
    {
        var text = YamlText.Block(
        [
            KeyValuePair.Create("a", (string?)"\"16.4\""),
            KeyValuePair.Create("b", (string?)"\"yes\""),
            KeyValuePair.Create("c", (string?)"\"secret:db/password\""),
            KeyValuePair.Create("d", (string?)"\"two words\""),
            KeyValuePair.Create("e", (string?)"\"ordering/orders-db\"")
        ]);

        Assert.AreEqual(
            """
            a: "16.4"
            b: "yes"
            c: "secret:db/password"
            d: "two words"
            e: ordering/orders-db
            """.ReplaceLineEndings("\n"),
            text);
    }

    // Why: a list an item a line marks the one item that changed; a map in a list keeps its first member on the dash's
    // line, as YAML is usually written, and an empty list or map, or nothing, is still said.
    [TestMethod]
    public void AList_IsWrittenAnItemALine_AndEmptyValuesAreSaid()
    {
        var text = YamlText.Block(
        [
            KeyValuePair.Create("hosts", (string?)"""[{"name":"a","port":80},"b"]"""),
            KeyValuePair.Create("none", (string?)"[]"),
            KeyValuePair.Create("nothing", (string?)"null"),
            KeyValuePair.Create("empty", (string?)"{}")
        ]);

        Assert.AreEqual(
            """
            empty: {}
            hosts:
              - name: a
                port: 80
              - b
            none: []
            nothing: null
            """.ReplaceLineEndings("\n"),
            text);
    }

    // Why: a value recorded as plain text rather than JSON is still a value; dropped, the input would read as removed.
    [TestMethod]
    public void TextThatIsNotJson_IsWrittenAsAString()
    {
        Assert.AreEqual("note: \"not json: at all\"", YamlText.Block([KeyValuePair.Create("note", (string?)"not json: at all")]));
    }

    // Why: a chart's object is shown whole as YAML, its fields in one order on both sides, so a diff marks only what
    // differs and the reader sees it as kubectl would print it.
    [TestMethod]
    public void AJsonObject_IsWrittenAsOneYamlDocument()
    {
        Assert.AreEqual(
            """
            apiVersion: v1
            kind: Service
            spec:
              ports:
                - port: 80
                  protocol: TCP
            """.ReplaceLineEndings("\n"),
            YamlText.Document("""{"kind":"Service","apiVersion":"v1","spec":{"ports":[{"protocol":"TCP","port":80}]}}"""));
        Assert.AreEqual(string.Empty, YamlText.Document("[]"));
    }
}
