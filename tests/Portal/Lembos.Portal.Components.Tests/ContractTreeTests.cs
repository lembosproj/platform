using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// An input or output read as a tree — its type's members below it, each with what is answered there — and the
/// type edited as selects that write the same schema back.
/// </summary>
[TestClass]
public class ContractTreeTests
{
    private const string Ingress =
        """{"type":"object","properties":{"enabled":{"type":"boolean"},"className":{"type":"string"},"host":{"type":"string"}},"required":["host"]}""";

    // Why: the members are what a reader came to see — which of them the blueprint answers, and with what.
    [TestMethod]
    public void AnObject_ShowsItsMembersBelowIt_EachWithItsAnswer()
    {
        var rows = ContractTree.Of("ingress", Ingress, required: false, description: null, declaredDefault: null,
            new Dictionary<string, ContractAnswer>
            {
                ["className"] = new(ContractTree.Reference, "environment.outputs.ingressClass")
            });

        Assert.AreSequenceEqual(["", "enabled", "className", "host"], rows.Select(row => row.Path).ToList());
        Assert.IsTrue(rows[0].HasChildren);
        Assert.AreEqual("environment.outputs.ingressClass", rows[2].Answer?.Text);
        Assert.IsTrue(rows[3].Required);
    }

    // Why: an object's default as one line of JSON is truncated in a cell; beside each member it is read whole.
    [TestMethod]
    public void AnObjectsDefault_IsReadMemberByMember()
    {
        var rows = ContractTree.Of("ingress", Ingress, false, null, """{"enabled":false}""", answers: null);

        Assert.IsNull(rows[0].Default);
        Assert.AreEqual("false", rows.Single(row => row.Path == "enabled").Default);
    }

    // Why: a provider repeated on every member of an object reads as noise, and an object whose members differ has
    // no one provider to show — its owner says whose it is, once per input.
    [TestMethod]
    public void AMemberSaysItsProvider_OnlyWhereItDiffersFromTheRowAbove()
    {
        // Given
        static object Bound(string path, string? provider, string? reference = null) =>
            new { Path = path, Provider = provider, Expression = reference is null ? null : Values.Reads(reference) };

        var image = Stub.Of<IInputDefinitionFields>(new
        {
            Name = "image",
            TypeSchema = """{"type":"object","properties":{"tag":{"type":"string"},"pullPolicy":{"type":"string"}}}""",
            Bindings = Stub.ListFor<IInputDefinitionFields>("Bindings", Bound("tag", null, "artifact.tag"), Bound("pullPolicy", "Spec"))
        });
        var lembos = Stub.Of<IInputDefinitionFields>(new
        {
            Name = "lembos",
            TypeSchema = """{"type":"object","properties":{"component":{"type":"string"},"slot":{"type":"string"}}}""",
            Bindings = Stub.ListFor<IInputDefinitionFields>("Bindings", Bound("component", null, "component.name"), Bound("slot", null, "environment.slot.name"))
        });

        // When
        var combined = ContractTree.Of(image);
        var uniform = ContractTree.Of(lembos);

        // Then
        Assert.AreEqual("Combined", combined[0].Owner);
        Assert.IsNull(combined[0].Provider);
        Assert.AreSequenceEqual(["Blueprint", "Spec"], combined.Skip(1).Select(row => row.Provider).ToList());
        Assert.AreEqual("Platform", uniform[0].Owner);
        Assert.AreEqual("Blueprint", uniform[0].Provider);
        Assert.IsTrue(uniform.Skip(1).All(row => row.Provider is null && row.Owner is null));
    }

    // Why: the read view spreads an object's default over its members; editing it as one line of JSON in the input's
    // cell was the same value in a shape nobody reads it in. Member by member, and saved as the one object it is.
    [TestMethod]
    public void AnObjectsDefault_IsEditedMemberByMember_AndSavedWhole()
    {
        // Given
        var draft = new InputDraft
        {
            Name = "autoscaling",
            Type = SchemaTypeDraft.From(
                """{"type":"object","properties":{"enabled":{"type":"boolean"},"limits":{"type":"object","properties":{"max":{"type":"integer"}}}}}"""),
            DeclaredDefault = """{"enabled":false,"extra":1}"""
        };

        // When
        draft.SetDefaultAt("limits.max", "10");
        draft.SetDefaultAt("enabled", null);
        draft.SetDefaultAt("limits.min", "{oops");

        // Then
        Assert.IsTrue(draft.SpreadsDefault);
        Assert.AreEqual("""{"extra":1,"limits":{"max":10}}""", draft.DeclaredDefault);
        Assert.AreEqual("10", draft.DefaultAt("limits.max"));
        Assert.AreEqual("{oops", draft.DefaultAt("limits.min"));
        StringAssert.Contains(draft.Problem(), "autoscaling.limits.min");
    }

    // Why: a property's provider, answer and default are kept by its path, and the name is typed a keystroke at a time
    // — renaming one, through an empty name on the way, used to leave all three behind under the old name.
    [TestMethod]
    public void RenamingAMember_CarriesWhatItHeld_EvenThroughAnEmptyName()
    {
        // Given
        var draft = new InputDraft
        {
            Name = "autoscaling",
            Type = SchemaTypeDraft.From(
                """{"type":"object","properties":{"limits":{"type":"object","properties":{"max":{"type":"integer"}}}}}"""),
            DeclaredDefault = """{"limits":{"max":10}}""",
            Whole = new BindingDraft { Shape = BindingDraft.None }
        };
        draft.MemberAt("limits.max").Provider = "Spec";

        // When
        draft.Rename(Row(draft, "limits"), string.Empty);
        draft.Rename(Row(draft, string.Empty, owner: true), "bounds");

        // Then
        Assert.AreEqual("""{"bounds":{"max":10}}""", draft.DeclaredDefault);
        Assert.AreEqual("Spec", draft.Members["bounds.max"].Provider);
        Assert.IsFalse(draft.Members.ContainsKey("limits.max"));
    }

    // Why: an object that names its members has no provider of its own — whose it is follows from them — so a side
    // named for the whole of it belongs on each member, and a member added later is the spec's until said otherwise.
    [TestMethod]
    public void AnObjectsSide_IsMovedOntoItsMembers_AndANewMemberIsTheSpecs()
    {
        // Given
        var draft = new InputDraft
        {
            Name = "autoscaling",
            Type = SchemaTypeDraft.From("""{"type":"object","properties":{"enabled":{"type":"boolean"},"max":{"type":"integer"}}}""")
        };

        // When
        draft.Spread();
        draft.Type.Properties.Add(new SchemaPropertyDraft());
        draft.Rename(Row(draft, string.Empty, owner: true), "min");

        // Then
        Assert.IsTrue(draft.BoundPerMember);
        Assert.IsFalse(draft.BindsWhole);
        Assert.AreSequenceEqual(
            ["enabled", "max", "min"], draft.Bindings().Where(binding => binding.Provider == "Spec").Select(binding => binding.Path).ToList(), SequenceOrder.InAnyOrder);
    }

    private static TypeRow Row(InputDraft draft, string path, bool owner = false) =>
        draft.Tree().First(row => row.Property is not null && (owner ? row.Property.Name.Length == 0 : row.Path == path));

    // Why: closing a branch must hide what is under it and nothing else — a sibling sharing a prefix included.
    [TestMethod]
    public void ClosingABranch_HidesOnlyWhatIsBelowIt()
    {
        var rows = ContractTree.Of("ingress", Ingress, false, null, null, null);

        var visible = ContractTree.Visible(rows, new HashSet<string> { string.Empty }).ToList();

        Assert.HasCount(1, visible);
    }

    // Why: saving a row from the selects must not drop what they do not edit — a minimum, a map's value type.
    [TestMethod]
    public void ATypeEditedAsSelects_KeepsWhatTheyDoNotOwn()
    {
        var schema = """{"type":"object","properties":{"replicas":{"type":"integer","minimum":1}},"additionalProperties":false}""";

        var draft = SchemaTypeDraft.From(schema);
        draft.Properties[0].Required = true;

        Assert.AreEqual(
            """{"type":"object","properties":{"replicas":{"minimum":1,"type":"integer"}},"required":["replicas"],"additionalProperties":false}""",
            draft.ToSchema());
    }

    // Why: a shape the selects cannot say is edited as JSON rather than flattened into something it is not.
    [TestMethod]
    public void AUnionOfTypes_IsEditedAsJson()
    {
        var draft = SchemaTypeDraft.From("""{"type":["string","integer"]}""");

        Assert.AreEqual(SchemaTypeDraft.Json, draft.Type);
        Assert.AreEqual("""{"type":["string","integer"]}""", draft.ToSchema());
    }

    // Why: a chart's schema and a contract document say "may be null" as a type list with "null". Read as JSON, a
    // nullable string was a schema to edit by hand, and the selects offered nothing a module's output commonly is.
    [TestMethod]
    public void AKindOrNull_IsTheKind_ThatMayBeNull()
    {
        var text = SchemaTypeDraft.From("""{"type":["string","null"]}""");
        var list = SchemaTypeDraft.From("""{"type":["null","array"],"items":{"type":"string"}}""");
        var closed = SchemaTypeDraft.From("""{"type":["string","null"],"enum":["a","b",null]}""");

        Assert.AreEqual(SchemaTypeDraft.Text, text.Type);
        Assert.IsTrue(text.Nullable);
        Assert.AreEqual("""{"type":["string","null"]}""", text.ToSchema());
        Assert.AreEqual(SchemaTypeDraft.List, list.Type);
        Assert.AreEqual("""{"type":["array","null"],"items":{"type":"string"}}""", list.ToSchema());
        Assert.AreEqual("""{"type":["string","null"],"enum":["a","b",null]}""", closed.ToSchema());

        text.Nullable = false;
        Assert.AreEqual("""{"type":"string"}""", text.ToSchema());

        // A closed set takes null only as one of its values.
        var sizes = SchemaTypeDraft.From("""{"enum":["small","large"]}""");
        sizes.Nullable = true;
        Assert.AreEqual("""{"enum":["small","large",null]}""", sizes.ToSchema());
        Assert.AreEqual("small, large", sizes.Values);
    }

    // Why: a module's type select offered integer, enum and JSON Schema, none of which a Terraform type expression
    // says, so a module's author was asked to choose among kinds their module cannot have. And no author is asked to
    // write a schema as JSON: the kinds say a type, and nullable says the union that was the common reason for one.
    [TestMethod]
    public void AModulesTypes_AreTerraformsKinds_AndNoToolOffersASchemaAsJson()
    {
        CollectionAssert.AreEqual(
            new[] { "string", "number", "bool", "object", "map", "list", "tuple", "any" },
            SchemaTypeDraft.KindsFor(Tools.Terraform).Select(kind => kind.Label).ToArray());
        CollectionAssert.AreEqual(
            new[] { "string", "integer", "number", "boolean", "enum", "object", "map", "array", "any" },
            SchemaTypeDraft.KindsFor(Tools.Helm).Select(kind => kind.Label).ToArray());
    }

    // Why: a tuple is a Terraform type, and a module's author could say one only as a schema written by hand. A list
    // that takes items past its positions is no tuple Terraform has, and stays as it was read.
    [TestMethod]
    public void ATuple_IsAType_PerPosition()
    {
        var pair = new SchemaTypeDraft();
        pair.Become(SchemaTypeDraft.Tuple);
        pair.Positions.Add(new SchemaTypeDraft { Type = SchemaTypeDraft.Number });

        Assert.IsNull(pair.Problem());
        Assert.AreEqual(
            """{"type":"array","prefixItems":[{"type":"string"},{"type":"number"}],"items":false,"minItems":2,"maxItems":2}""",
            pair.ToSchema());
        Assert.AreEqual(SchemaTypeDraft.Json,
            SchemaTypeDraft.From("""{"type":"array","prefixItems":[{"type":"string"}],"items":true}""").Type);

        pair.Positions.Clear();
        Assert.IsNotNull(pair.Problem());
    }

    // Why: "array or null" read as a kind of its own, and the items it holds went unsaid.
    [TestMethod]
    public void AKindOrNull_ReadsAsTheKind_ThenOrNull()
    {
        Assert.AreEqual("string or null", SchemaText.TypeOf("""{"type":["string","null"]}"""));
        Assert.AreEqual("array of string or null", SchemaText.TypeOf("""{"type":["array","null"],"items":{"type":"string"}}"""));
        Assert.AreEqual("string or integer", SchemaText.TypeOf("""{"type":["string","integer"]}"""));
    }

    // Why: a closed set of words is typed as words; numbers and booleans stay what they are.
    [TestMethod]
    public void AClosedSet_IsWrittenFromWhatIsTyped()
    {
        var draft = new SchemaTypeDraft();
        draft.Become(SchemaTypeDraft.OneOf);
        draft.Values = "small, large, 3";

        Assert.AreEqual("""{"enum":["small","large",3]}""", draft.ToSchema());
    }

    // Why: the server refuses an input answered both whole and member by member, so the draft sends only one.
    [TestMethod]
    public void AnInputAnsweredWhole_SendsNoMemberAnswers()
    {
        var draft = new InputDraft { Name = "ingress", Type = SchemaTypeDraft.From(Ingress) };
        draft.MemberAt("host").Shape = BindingDraft.Template;
        draft.MemberAt("host").Text = "{{ component.name }}";

        Assert.HasCount(1, draft.Bindings());

        draft.Whole = new BindingDraft { Shape = BindingDraft.Literal, Text = """{"enabled":true}""" };

        Assert.AreEqual(string.Empty, draft.Bindings().Single().Path);
    }

    // Why: a string map — tags, labels, annotations — declares no members, so "object" sent a reader looking for
    // fields that are not there, and its entries existed only as one JSON blob in the resolved column.
    [TestMethod]
    public void AMap_IsSaidAsOne_AndItsEntriesReadOneByOne()
    {
        const string tags = """{"type":"object","additionalProperties":{"type":"string"}}""";

        Assert.AreEqual("map of string", SchemaText.TypeOf(tags));
        Assert.IsTrue(SchemaText.IsMap(tags));
        Assert.IsFalse(SchemaText.IsMap("""{"type":"object","properties":{"cpu":{"type":"string"}}}"""));
        Assert.AreSequenceEqual(
            ["environment=\"sandbox\"", "managed-by=\"lembos\""],
            SchemaText.Entries("""{"environment":"sandbox","managed-by":"lembos"}""")
                .Select(entry => $"{entry.Key}={entry.Json}").ToList());
    }

    // Why: a map — Terraform's map(string), a chart's labels — is a type a module declares, so the type editor must
    // be able to say it: read as an object it offered "Add property" for keys that are the author's, and saving it
    // wrote properties the module never declared.
    [TestMethod]
    public void AMap_IsAShapeOfItsOwn_AndRoundTrips()
    {
        const string tags = """{"type":"object","additionalProperties":{"type":"string"},"description":"Labels."}""";

        var draft = SchemaTypeDraft.From(tags);

        Assert.AreEqual(SchemaTypeDraft.Map, draft.Type);
        Assert.AreEqual(SchemaTypeDraft.Text, draft.Items!.Type);
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(tags), System.Text.Json.Nodes.JsonNode.Parse(draft.ToSchema()!)));

        // An object is closed unless the author opens it — never left with the map's value type.
        draft.Become(SchemaTypeDraft.Object);
        Assert.IsFalse(System.Text.Json.Nodes.JsonNode.Parse(draft.ToSchema()!)!["additionalProperties"]!.GetValue<bool>());
    }

    // Why: whether an object takes other keys and whether a list is a set are decisions the version states; reading
    // one and saving it must keep it, and a tuple must survive a save whole, as a module's import writes it.
    [TestMethod]
    public void OpenKeys_UniqueItems_AndATuple_RoundTrip()
    {
        var open = SchemaTypeDraft.From("""{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":true}""");
        var set = SchemaTypeDraft.From("""{"type":"array","items":{"type":"string"},"uniqueItems":true}""");
        const string tuple = """{"type":"array","prefixItems":[{"type":"string"}],"items":false,"minItems":1,"maxItems":1}""";

        Assert.IsTrue(open.OpenKeys);
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.Parse(open.ToSchema()!)!["additionalProperties"]!.GetValue<bool>());
        Assert.IsTrue(set.Unique);
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.Parse(set.ToSchema()!)!["uniqueItems"]!.GetValue<bool>());
        Assert.AreEqual(SchemaTypeDraft.Tuple, SchemaTypeDraft.From(tuple).Type);
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(tuple), System.Text.Json.Nodes.JsonNode.Parse(SchemaTypeDraft.From(tuple).ToSchema()!)));
    }

    // Why: a set and a tuple read as what they are, and a module's own checks are said where the input is read.
    [TestMethod]
    public void ASetATupleAndTheModulesChecks_ReadAsWhatTheyAre()
    {
        Assert.AreEqual("set of string", SchemaText.TypeOf("""{"type":"array","items":{"type":"string"},"uniqueItems":true}"""));
        Assert.AreEqual("tuple of string, number",
            SchemaText.TypeOf("""{"type":"array","prefixItems":[{"type":"string"},{"type":"number"}],"items":false}"""));
        Assert.AreEqual("map of one type", SchemaText.TypeOf("""{"type":"object","x-lembos-uniform":true}"""));

        var rows = ContractTree.Of("cidr", """{"type":"string","x-lembos-validations":["Must be a valid CIDR block."]}""",
            required: true, description: null, declaredDefault: null, answers: null);

        Assert.AreSequenceEqual(["Must be a valid CIDR block."], rows[0].Checks!.ToList());
    }

    // Why: a dependency's output offered for a value it cannot be is a draft that reads wrongly at publish; the
    // list only offers what fits, and an output that declares no type is never hidden, since nothing rules it out.
    [TestMethod]
    public void ADependencyOutput_IsOfferedOnlyWhereItsTypeFits()
    {
        const string number = """{"type":"number"}""";

        Assert.IsTrue(SchemaText.Fits(number, """{"type":"integer"}"""));
        Assert.IsFalse(SchemaText.Fits("""{"type":"integer"}""", number));
        Assert.IsFalse(SchemaText.Fits("""{"type":"string"}""", number));
        Assert.IsTrue(SchemaText.Fits("""{"type":["string","null"]}""", """{"type":"string"}"""));
        Assert.IsTrue(SchemaText.Fits("""{"type":"string"}""", null));
        Assert.IsTrue(SchemaText.Fits(null, number));
    }

    // Why: a map's or a list's entries each say their own type, and an enum's values are what an editor offers, so a
    // cell that repeated them beside the kind said everything twice; the whole type stays on hover.
    [TestMethod]
    public void ACollectionOrAnEnum_IsSaidByItsKind()
    {
        Assert.AreEqual("map", SchemaText.Brief("map of string"));
        Assert.AreEqual("map", SchemaText.Brief("map of one type"));
        Assert.AreEqual("array", SchemaText.Brief("array of object"));
        Assert.AreEqual("set", SchemaText.Brief("set of string"));
        Assert.AreEqual("tuple", SchemaText.Brief("tuple of string, number"));
        Assert.AreEqual("enum", SchemaText.Brief("enum: small, medium"));
        Assert.AreEqual("string or null", SchemaText.Brief("string or null"));
    }
}
