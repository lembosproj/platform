using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The builders' values as stored: a list written whole with each part answered another way at its item's place, a
/// map an entry each — read back exactly as written.
/// </summary>
[TestClass]
public class ValueBuilderTests
{
    private static readonly JsonSchemaNode Port = JsonSchemaNode.Parse(
        """{"type":"object","properties":{"name":{"type":"string"},"port":{"type":"integer"}}}""");

    // Why: a member read from a dependency cannot sit inside the list's JSON; written at its item's place it is placed
    // there when the list resolves, and read back into the same item, not appended as a new one.
    [TestMethod]
    public void AListItemsMemberAnsweredOnItsOwn_IsWrittenAtItsPlace_AndReadBackIntoTheItem()
    {
        var items = new List<ListItem>
        {
            new() { Members = { ["name"] = new Answer { Mode = Answer.Value, Json = "\"http\"" }, ["port"] = new Answer { Mode = Answer.Value, Json = "8080" } } },
            new() { Members = { ["name"] = new Answer { Mode = Answer.Value, Json = "\"admin\"" }, ["port"] = new Answer { Mode = Answer.Template, Text = "{{ environment.outputs.adminPort }}" } } }
        };

        var written = ListItem.Write("ports", items, Port);

        Assert.AreEqual("""[{"name":"http","port":8080},{"name":"admin"}]""", written[0].Expression.Literal);
        Assert.AreEqual("ports[1].port", written[1].Name);

        var read = ListItem.Read(
        [
            Values.Literal("ports", written[0].Expression.Literal!),
            Values.Template("ports[1].port", "{{ environment.outputs.adminPort }}")
        ], "ports", Port);

        Assert.HasCount(2, read);
        Assert.AreEqual(Answer.Template, read[1].Members["port"].Mode);
        Assert.AreEqual("\"admin\"", read[1].Members["name"].Json);
    }

    // Why: a secret is its pointer — path, key, version — and a sheet that dropped one on the way back would save a
    // reference to another secret, or to none, the next time the author pressed Save.
    [TestMethod]
    public void ASecret_IsWrittenAsItsPointer_AndReadBackAsOne()
    {
        var answer = new Answer
        {
            Mode = Answer.Secret,
            Text = " secret/{{ environment.name }}/cart ",
            SecretKey = "password",
            SecretVersion = "  "
        };

        var written = answer.Written("database")!;

        var secret = written.Expression.Secret!;
        Assert.AreEqual("secret/{{ environment.name }}/cart", secret.VaultPath);
        Assert.AreEqual("password", secret.Key);
        Assert.IsNull(secret.Version, "a version left blank reads what is current, and is not sent as an empty one");

        var read = Answer.Of(Values.Secret("database", secret.VaultPath, "password", "3"));

        Assert.AreEqual(Answer.Secret, read.Mode);
        Assert.AreEqual("secret/{{ environment.name }}/cart", read.Text);
        Assert.AreEqual("3", read.SecretVersion);
    }

    // Why: a secret with no key names a whole vault path, which no mount can read — the sheet withholds the save.
    [TestMethod]
    public void ASecretWithNoKey_IsNotComplete()
    {
        Assert.IsFalse(new Answer { Mode = Answer.Secret, Text = "secret/cart" }.IsComplete);
        Assert.IsTrue(new Answer { Mode = Answer.Secret, Text = "secret/cart", SecretKey = "password" }.IsComplete);
    }

    // Why: a map's entry set on its own lies over one written whole — read back once, as the newer answer.
    [TestMethod]
    public void AMapsEntries_AreReadFromTheWholeAndFromEachEntry_TheEntryWinning()
    {
        var entries = MapEntry.Read([Values.Literal("labels", """{"team":"checkout","tier":"1"}"""), Values.Literal("labels.tier", "\"2\"")], "labels");

        Assert.AreSequenceEqual(["team", "tier"], entries.Select(entry => entry.Key).ToList());
        Assert.AreEqual("\"2\"", entries.Single(entry => entry.Key == "tier").Answer.Json);
        Assert.AreSequenceEqual(["labels.team", "labels.tier"], MapEntry.Write("labels", entries).Select(value => value.Name).ToList());
    }

    // Why: a map's entry is named by its key, and Kubernetes keys hold dots. Joined with a dot, nodeSelector's
    // lembos.dev/role entry was stored as nodeSelector.lembos.dev/role, which the Orchestrator placed as
    // {lembos: {"dev/role": ...}} and the table showed the same way (found in the AKS install test of 1.0.0-rc.1).
    [TestMethod]
    public void AKeyWithADot_IsWrittenQuoted_ReadBackAsOneKey_AndShownAsOne()
    {
        var entries = new List<MapEntry> { new() { Key = "lembos.dev/role", Answer = new Answer { Mode = Answer.Value, Json = "\"cache\"" } } };

        var written = MapEntry.Write("nodeSelector", entries);

        Assert.AreEqual("nodeSelector[\"lembos.dev/role\"]", written.Single().Name);
        var stored = Values.Literal(written.Single().Name, "\"cache\"");
        Assert.AreEqual("lembos.dev/role", MapEntry.Read([stored], "nodeSelector").Single().Key);
        Assert.AreEqual("""{"nodeSelector":{"lembos.dev/role":"cache"}}""", Lembos.Portal.Components.Shared.Contract.SuppliedValues.Json([stored]));
    }

    // Why: a key with a dot stored before keys were quoted still reads back as the key it was, so a sheet opened on it
    // writes it again, quoted, instead of losing it.
    [TestMethod]
    public void AKeyStoredBeforeQuoting_IsReadBackWhole()
    {
        var entries = MapEntry.Read([Values.Literal("nodeSelector.lembos.dev/role", "\"cache\"")], "nodeSelector");

        Assert.AreEqual("lembos.dev/role", entries.Single().Key);
        Assert.AreEqual("nodeSelector[\"lembos.dev/role\"]", MapEntry.Write("nodeSelector", entries).Single().Name);
    }

    // Why: an object entry answered a field at a time keeps its quoted key, and each field is read back into it.
    [TestMethod]
    public void AnObjectEntryWithADotInItsKey_ReadsItsFieldsBackIntoTheEntry()
    {
        var entries = new List<MapEntry>
        {
            new()
            {
                Key = "cart.db",
                Answer = new Answer(),
                Members =
                {
                    ["endpoint"] = new Answer { Mode = Answer.Value, Json = "\"postgres:5432\"" },
                    ["url"] = new Answer { Mode = Answer.Value, Json = "\"postgresql://postgres:5432/cart\"" }
                }
            }
        };

        var written = MapEntry.Write("resourceBindings", entries, Binding);

        Assert.AreSequenceEqual(
            ["resourceBindings[\"cart.db\"].endpoint", "resourceBindings[\"cart.db\"].url"],
            written.Select(value => value.Name).ToList());

        var read = MapEntry.Read([.. written.Select(value => Values.Literal(value.Name, value.Expression.Literal!))], "resourceBindings", Binding);
        Assert.AreEqual("cart.db", read.Single().Key);
        Assert.AreSequenceEqual(["endpoint", "url"], read.Single().Members.Keys.Order(StringComparer.Ordinal).ToList());
    }

    private static readonly JsonSchemaNode Binding = JsonSchemaNode.Parse(
        """{"type":"object","properties":{"endpoint":{"type":"string"},"url":{"type":"string"},"secretRef":{"type":"string"}}}""");

    // Why: a binding's endpoint and its secret's path come from two outputs of one resource. Answered only whole, an entry
    // could not read either from a dependency, and the Portal could not wire a component to what it depends on.
    [TestMethod]
    public void AnObjectEntry_IsAnsweredAFieldAtATime_EachFieldItsOwnValue()
    {
        var entries = new List<MapEntry>
        {
            new()
            {
                Key = "cartDb",
                Answer = new Answer(),
                Members =
                {
                    ["endpoint"] = new Answer { Mode = Answer.Dependency, Target = $"resource:{Guid.Empty}", Output = "endpoint" },
                    ["secretRef"] = new Answer { Mode = Answer.Value, Json = "\"postgres-app\"" }
                }
            }
        };

        var written = MapEntry.Write("resourceBindings", entries, Binding);

        Assert.AreSequenceEqual(
            ["resourceBindings.cartDb.endpoint", "resourceBindings.cartDb.secretRef"],
            written.Select(value => value.Name).ToList());
        Assert.AreEqual("endpoint", written[0].Expression.Reference!.Dependency!.Output);
        Assert.IsTrue(MapEntry.AreComplete(entries, Binding));
    }

    // Why: read back, each field lands in its entry rather than becoming an entry named "cartDb.endpoint"; and an entry
    // written whole as JSON is opened into its fields, so it can be edited a field at a time too.
    [TestMethod]
    public void AnObjectEntrysFields_AreReadBackIntoTheirEntry()
    {
        var entries = MapEntry.Read(
        [
            Values.Literal("resourceBindings", """{"cache":{"url":"redis://cart-cache.eu-west.svc:6379"}}"""),
            Values.Template("resourceBindings.cartDb.endpoint", "{{ environment.slot.name }}"),
            Values.Literal("resourceBindings.cartDb.secretRef", "\"postgres-app\"")
        ], "resourceBindings", Binding);

        Assert.AreSequenceEqual(["cache", "cartDb"], entries.Select(entry => entry.Key).ToList());
        var cartDb = entries.Single(entry => entry.Key == "cartDb");
        Assert.IsTrue(cartDb.ByMember);
        Assert.AreEqual(Answer.Template, cartDb.Members["endpoint"].Mode);
        Assert.AreEqual("\"postgres-app\"", cartDb.Members["secretRef"].Json);
        Assert.AreEqual("\"redis://cart-cache.eu-west.svc:6379\"", entries.Single(entry => entry.Key == "cache").Members["url"].Json);
    }

    // Why: a map of plain values keeps its keys whole, dots and all — "app.kubernetes.io/name" is one label, not a field.
    [TestMethod]
    public void APlainMapsKey_KeepsItsDots()
    {
        var entries = MapEntry.Read([Values.Literal("labels.app.kubernetes.io/name", "\"cart\"")], "labels",
            JsonSchemaNode.Parse("""{"type":"string"}"""));

        Assert.AreEqual("app.kubernetes.io/name", entries.Single().Key);
    }

    // Why: a required member left to "Default" where nothing stands is a value the module refuses at plan — the sheet
    // withholds the save instead, and a new item starts with its required members ready for a value.
    [TestMethod]
    public void ARequiredMember_LeftUnsetWithNothingStanding_IsNotAnswered()
    {
        var port = JsonSchemaNode.Parse(
            """{"type":"object","required":["name"],"properties":{"name":{"type":"string"},"port":{"type":"integer"}}}""");
        var item = ListItem.New(port);

        Assert.AreEqual(Answer.Value, item.Members["name"].Mode);
        Assert.IsFalse(item.Members.ContainsKey("port"));

        var unset = new Dictionary<string, Answer> { ["name"] = new() };
        Assert.IsFalse(ObjectAnswers.AreAnswered(port, unset, _ => Standing.Nothing));
        Assert.IsTrue(ObjectAnswers.AreAnswered(port, unset, _ => new Standing("\"http\"", null, null)));
    }
}
