using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>How a list of objects reads in a version's inputs: as its items, each closed until opened.</summary>
[TestClass]
public class InputsTableTests : PortalTestContext
{
    private static IInputDefinitionFields Ports() => Stub.Of<IInputDefinitionFields>(new
    {
        Id = Guid.CreateVersion7(),
        Name = "ports",
        Order = 0,
        Required = false,
        TypeSchema = """{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"port":{"type":"integer"}}}}""",
        Providers = (IReadOnlyList<string>)["Spec"]
    });

    // Why: the item type's members drawn once under the list read as though the list were an object with those
    // fields — a reader could not tell there were two ports, nor which value was whose.
    [TestMethod]
    public void AListOfObjects_ReadsAsItsItems_EachClosedUntilOpened()
    {
        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Ports()])
            .Add(table => table.Supplied, """{"ports":[{"name":"http","port":8080},{"name":"metrics","port":9090}]}"""));

        Assert.Contains("2 items", cut.Markup);
        Assert.Contains("#1 · http", cut.Markup);
        Assert.Contains("#2 · metrics", cut.Markup);
        Assert.DoesNotContain("8080", cut.Markup);

        cut.Find("[aria-label='Show item 1 of ports']").Click();

        Assert.Contains("8080", cut.Markup);
        Assert.DoesNotContain("9090", cut.Markup);
    }

    // Why: an item's label is its type's first member's value — no name a component happens to use is privileged,
    // and the order a resolution wrote the keys in does not move it — and a list of plain values has nothing to open,
    // so each value reads on its item's row.
    [TestMethod]
    public void AnItemIsLabelledByItsFirstMember_AndAPlainItemReadsAsItsValue()
    {
        var hosts = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "hosts",
            Order = 1,
            Required = false,
            TypeSchema = """{"type":"array","items":{"type":"string"}}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Ports(), hosts])
            .Add(table => table.Supplied, """{"ports":[{"port":8080,"name":"http"}],"hosts":["a.example.com","b.example.com"]}"""));

        Assert.Contains("#1 · http", cut.Markup);
        Assert.Contains("a.example.com", cut.Markup);
        Assert.Contains("b.example.com", cut.Markup);
        Assert.IsEmpty(cut.FindAll("[aria-label='Show item 1 of hosts']"));
    }

    // Why: stacked on a phone, the table has no head, and each value is named by the heading its style carries for
    // its column. A style that drifted from the head named a value wrongly, and nothing failed.
    [TestMethod]
    public void StackedRows_NameEachValue_ByItsColumnsHeading()
    {
        var full = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [Database()]));
        var beside = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Database()])
            .Add(table => table.Supplied, "{}")
            .Add(table => table.ValueLabel, "Given \"here\""));

        CollectionAssert.AreEqual(
            new[] { "Name", "Type", "Owner", "Provider", "Value", "Default" },
            full.FindAll("thead th").Select(heading => heading.TextContent).ToArray());
        Assert.AreEqual(
            """--contract-col-1:"Name";--contract-col-2:"Type";--contract-col-3:"Owner";--contract-col-4:"Provider";--contract-col-5:"Value";--contract-col-6:"Default";""",
            full.Find(".contract-stack").GetAttribute("style"));
        Assert.AreEqual(
            """--contract-col-1:"Name";--contract-col-2:"Type";--contract-col-3:"Given \"here\"";""",
            beside.Find(".contract-stack").GetAttribute("style"));
    }

    private static IInputDefinitionFields Database() => Stub.Of<IInputDefinitionFields>(new
    {
        Id = Guid.CreateVersion7(),
        Name = "database",
        Order = 0,
        Required = false,
        TypeSchema = """{"type":"object","properties":{"host":{"type":"string"},"port":{"type":"integer","default":5432}}}""",
        Providers = (IReadOnlyList<string>)["Spec"]
    });

    // Why: an object answered whole by a secret has no members written; drawn member by member it read as though it
    // were left to its defaults, and the secret the module is handed was said nowhere.
    [TestMethod]
    public void AnObjectAnsweredWholeByASecret_ReadsAsItsPointer_AndItsMembersSayNothing()
    {
        var resolved = """{"database":{"secretRef":{"vault":"secret/prod/cart","key":"password","version":"3"}}}""";

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Database()])
            .Add(table => table.Supplied, "{}")
            .Add(table => table.Resolved, resolved)
            .Add(table => table.ResolvedInValue, true));

        Assert.Contains("secret:secret/prod/cart#password@3", cut.Markup);
        Assert.DoesNotContain("5432", cut.Markup);
    }

    // Why: a member set on its own is stored under its dotted name; read as a key of that name, the member's row
    // showed nothing, and a layer that set it looked as though it said nothing.
    [TestMethod]
    public void AMemberSetOnItsOwn_ReadsOnItsRow()
    {
        var image = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "image",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"object","properties":{"repository":{"type":"string"},"pullPolicy":{"type":"string"}}}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var supplied = SuppliedValues.Json([
            Values.Literal("image.pullPolicy", "\"IfNotPresent\"")
        ]);

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [image])
            .Add(table => table.Supplied, supplied));

        Assert.AreEqual("""{"image":{"pullPolicy":"IfNotPresent"}}""", supplied);
        Assert.Contains("IfNotPresent", cut.Markup);
    }

    // Why: a second column beside the value read as a second thing the layer says. Where the value is known it is
    // what a reader came for, so it comes first, and where it comes from — inherited, a reference — under it; a value
    // set where it is read says nothing more, and a place not known yet still shows what is written there.
    [TestMethod]
    public void AKnownValue_ReadsFirst_ThenWhereItComesFrom()
    {
        var replicas = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "replicas",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"integer"}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var sources = ValueSource.Of(
            [Values.Literal("ports", """[{"name":"http","port":8080}]""")],
            [Values.Literal("replicas", "2")],
            "Common");

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [replicas, Ports()])
            .Add(table => table.Supplied, """{"ports":[{"name":"http","port":8080}]}""")
            .Add(table => table.Resolved, """{"replicas":2,"ports":[{"name":"http","port":8080}]}""")
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, sources));

        Assert.AreSequenceEqual(["Name", "Type", "Value"], cut.FindAll("th").Select(th => th.TextContent.Trim()).ToList());
        var known = cut.FindAll(".sourced").Select(cell => cell.TextContent.Trim()).ToList();
        Assert.Contains(text => text.StartsWith('2') && text.EndsWith("inherited: Common"), known, string.Join(" | ", known));
        Assert.Contains("1 item", known);
    }

    // Why: an object set whole is laid over its default member by member, so a member it leaves out is still the
    // blueprint's; calling it inherited named the wrong layer as where to change it.
    [TestMethod]
    public void AMemberAWholeValueLeavesOut_IsNotSaidToComeFromIt()
    {
        var sources = ValueSource.Of(
            [],
            [Values.Literal("ingress", """{"enabled":false}""")],
            "Common");

        Assert.AreEqual(ValueSource.Inherited, ValueSource.At(sources, "ingress", "enabled")?.Word);
        Assert.IsNull(ValueSource.At(sources, "ingress", "className"));
    }

    private static IInputDefinitionFields Bindings() => Stub.Of<IInputDefinitionFields>(new
    {
        Id = Guid.CreateVersion7(),
        Name = "resourceBindings",
        Order = 0,
        Required = false,
        TypeSchema = """{"type":"object","additionalProperties":{"type":"object","properties":{"endpoint":{"type":"string"},"url":{"type":"string"},"secretRef":{"type":"string"}}}}""",
        Providers = (IReadOnlyList<string>)["Spec"]
    });

    // Why: a map of bindings read from dependencies resolves to nothing on Common, which reads only literals, so its
    // row drew what was written whole — a line of JSON with from:resource:<id> in it that nobody could follow.
    [TestMethod]
    public void AMapOfBindings_ReadsAnEntryAndAFieldARow_EachFromWhereItComes()
    {
        var resource = Guid.CreateVersion7();
        var supplied = """{"resourceBindings":{"cartDb":{"endpoint":"from:resource:""" + resource
                       + """:endpoint","secretRef":"postgres-app"}}}""";
        var sources = new Dictionary<string, ValueSource>(StringComparer.Ordinal)
        {
            ["resourceBindings.cartDb.endpoint"] = new(ValueSource.Ref, "resource output endpoint"),
            ["resourceBindings.cartDb.secretRef"] = new(ValueSource.SetHere)
        };

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Bindings()])
            .Add(table => table.Supplied, supplied)
            .Add(table => table.Resolved, "{}")
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, sources));

        Assert.Contains("1 entry", cut.Markup);
        Assert.Contains("2 fields", cut.Markup);
        Assert.Contains("resource output endpoint", cut.Markup);
        Assert.Contains("postgres-app", cut.Markup);
        Assert.DoesNotContain("from:resource", cut.Markup);
    }

    private static IInputValueFields BindingField(string name, Guid resource, string output) =>
        Values.Dependency(name, "Resource", resource, output);

    // Why: a map written an entry's field at a time has no value of its own, so its row found no source and fell
    // back to the blueprint's default — "1 entry · default" on a map whose every value was set on that layer.
    [TestMethod]
    public void AMapWrittenAFieldAtATime_SaysTheLayerItsValuesAreSetOn()
    {
        var resource = Guid.CreateVersion7();
        var supplied = """{"resourceBindings":{"cartDb":{"endpoint":"from:Resource:""" + resource + """:endpoint"}}}""";
        var written = BindingField("resourceBindings.cartDb.endpoint", resource, "endpoint");

        var here = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Bindings()])
            .Add(table => table.Supplied, supplied)
            .Add(table => table.Resolved, "{}")
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, ValueSource.Of([written], [], "Common")));

        var below = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Bindings()])
            .Add(table => table.Supplied, supplied)
            .Add(table => table.Resolved, "{}")
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, ValueSource.Of([], [written], "Common")));

        Assert.AreEqual("1 entry", here.FindAll(".sourced")[0].TextContent.Trim());
        Assert.AreEqual("inherited: Common", Squash(below.FindAll(".sourced")[0].QuerySelector(".sourced-from")!.TextContent));
    }

    // Why: below Common a binding resolves only once its resource is placed there, and until then the map's row read
    // the blueprint's "{} default" — as though nothing were bound — with no entries under it.
    [TestMethod]
    public void AMapInheritedAndNotKnownYet_ReadsAsWrittenAbove()
    {
        var resource = Guid.CreateVersion7();
        var written = BindingField("resourceBindings.cartDb.endpoint", resource, "endpoint");
        var sources = ValueSource.Of([], [written], "Common", new Dictionary<Guid, string> { [resource] = "checkout/cart-db" });

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [Bindings()])
            .Add(table => table.Supplied, "{}")
            .Add(table => table.Resolved, "{}")
            .Add(table => table.Written, SuppliedValues.Json([written]))
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, sources));

        var rows = cut.FindAll(".sourced");
        Assert.StartsWith("1 entry", rows[0].TextContent.Trim());
        Assert.AreEqual("inherited: Common", Squash(rows[0].QuerySelector(".sourced-from")!.TextContent));
        Assert.AreEqual("ref: checkout/cart-db · endpoint", Squash(rows[1].TextContent));
    }

    // Why: a reference stores only the resource's id, so two bindings' endpoint rows read "resource output endpoint"
    // alike and differed only by the entry they sat under.
    [TestMethod]
    public void AReferenceToADependency_IsNamedByIt()
    {
        var resource = Guid.CreateVersion7();
        var sources = ValueSource.Of(
            [BindingField("resourceBindings.cartDb.endpoint", resource, "endpoint")], [], "Common",
            new Dictionary<Guid, string> { [resource] = "checkout/cart-db" });

        Assert.AreEqual("checkout/cart-db · endpoint", sources["resourceBindings.cartDb.endpoint"].Detail);
        Assert.AreEqual(
            "resource output endpoint",
            ValueSource.Of([BindingField("resourceBindings.cartDb.endpoint", resource, "endpoint")], [], "Common")["resourceBindings.cartDb.endpoint"].Detail);
    }

    private static string Squash(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    // Why: a map typed "additionalProperties": true — a slot's dimensions — was indexed as though it named fields,
    // which threw while the environment version page rendered, and the page answered 500.
    [TestMethod]
    public void AMapOfAnything_ReadsItsEntries_AsValues()
    {
        var dimensions = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "dimensions",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"object","additionalProperties":true}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var cut = Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, [dimensions])
            .Add(table => table.Supplied, """{"dimensions":{"region":"eu-west"}}""")
            .Add(table => table.Resolved, """{"dimensions":{"region":"eu-west"}}""")
            .Add(table => table.ResolvedInValue, true));

        Assert.Contains("region", cut.Markup);
        Assert.Contains("eu-west", cut.Markup);
    }

    // Why: on the blueprint's own page, a map it answers read as a line of JSON, while a spec's page reads the same
    // map an entry a row. The two pages said one value two ways.
    [TestMethod]
    public void AMapTheBlueprintAnswers_ReadsAsItsEntries()
    {
        var tags = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "tags",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"object","additionalProperties":{"type":"string"}}""",
            Bindings = Stub.ListFor<IInputDefinitionFields>("Bindings",
                new { Path = string.Empty, Provider = (string?)null, Expression = Values.LiteralAnswer("""{"managed-by":"lembos","team":"cache"}""") })
        });

        var cut = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [tags]));

        Assert.Contains("2 entries", cut.Markup);
        Assert.DoesNotContain("{&quot;managed-by&quot;", cut.Markup);
        Assert.DoesNotContain("{\"managed-by\"", cut.Markup);
        Assert.IsTrue(cut.FindAll("code").Any(code => code.TextContent == "managed-by"));
        Assert.Contains("lembos", cut.Markup);

        // Read in full, each entry row has the table's columns, no more.
        var columns = cut.Find("thead tr").Children.Length;
        Assert.IsTrue(cut.FindAll("tbody tr").All(row => row.Children.Length == columns));
    }

    // Why: a list's default ran off its cell as a line of JSON, cut where the column ended; the value column counts a
    // list's items, so the default does too, with the whole of it on hover.
    [TestMethod]
    public void AListsDefault_ReadsAsItsCount()
    {
        var ports = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "ports",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"port":{"type":"integer"}}}}""",
            DeclaredDefault = """[{"name":"http","port":8080}]""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var cut = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [ports]));

        Assert.Contains("1 item", cut.Markup);
        Assert.DoesNotContain("8080", cut.Markup);
    }

    // Why: read in full, the table was laid out from its content, and a long default or a nested name widened it past
    // its card, so the reader scrolled it sideways. The widths are the stylesheet's, on columns it can reach: a class
    // on a column the scoped stylesheet does not carry its attribute to would style nothing, and the owner a narrow
    // card drops would stay.
    [TestMethod]
    public void ReadInFull_TheColumnsAreTheStylesheets_ToKeepTheTableToItsCard()
    {
        var cut = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [Ports()]));

        var wrapper = cut.Find(".contract-full");
        var scope = wrapper.Attributes.Single(attribute => attribute.Name.StartsWith("b-", StringComparison.Ordinal)).Name;
        var columns = cut.FindAll(".contract-full colgroup col");

        Assert.AreSequenceEqual(
            ["contract-name", "contract-type", "contract-owner", "contract-provider", "", ""],
            [.. columns.Select(column => column.ClassName ?? "")]);
        Assert.IsTrue(columns.All(column => column.HasAttribute(scope)));
        Assert.IsTrue(columns.All(column => !column.HasAttribute("style")));
        Assert.AreSequenceEqual(
            ["Name", "Type", "Owner", "Provider", "Value", "Default"],
            [.. cut.FindAll("th").Select(th => th.TextContent.Trim())]);
    }

    // Why: a module's paragraph about one input stood under its name in full, and the rows after it slid out of view;
    // cut mid-word, the start read as a different word.
    [TestMethod]
    public void ALongDescription_IsCutAtAWord_AndAShortOneReadsWhole()
    {
        const string longer = "How many copies of the service run at once. Each copy is a pod, scheduled on its own "
            + "node where the cluster has room, so a node lost takes one copy with it rather than all of them.";
        var replicas = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "replicas",
            Description = longer,
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"integer"}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });
        var port = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "port",
            Description = "The port the service listens on.",
            Order = 1,
            Required = false,
            TypeSchema = """{"type":"integer"}""",
            Providers = (IReadOnlyList<string>)["Spec"]
        });

        var cut = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [replicas, port]));

        var shown = ContractPresentation.CutDescription(longer);
        Assert.IsNotNull(shown);
        Assert.IsLessThanOrEqualTo(ContractPresentation.DescriptionLength, shown.Length);
        Assert.AreEqual("How many copies of the service run at once. Each copy is a pod, scheduled on…", shown);
        Assert.Contains(shown, cut.Markup);
        Assert.DoesNotContain("rather than all of them", cut.Markup);
        Assert.Contains("The port the service listens on.", cut.Markup);
    }

    // Why: a limit narrows the tool's type, and the type cell is where a reader looks for what a spec may send. Shown
    // nowhere but the sheet, a spec author would learn of it only from a refusal.
    [TestMethod]
    public void ALimit_IsSaidUnderTheTypeItNarrows()
    {
        var replicas = Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = "replicas",
            Order = 0,
            Required = false,
            TypeSchema = """{"type":"integer","minimum":0}""",
            Providers = (IReadOnlyList<string>)["Spec"],
            Limits = Stub.ListFor<IInputDefinitionFields>("Limits", new { Path = "", Keyword = "Maximum", Word = "maximum", Value = "20" })
        });

        var cut = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [replicas]));
        var shown = Render<InputsTable>(parameters => parameters.Add(table => table.Inputs, [replicas]).Add(table => table.Compact, true));

        Assert.AreEqual("at most 20", cut.Find("[title='Limited by the blueprint']").TextContent.Trim());
        Assert.IsEmpty(shown.FindAll("[title='Limited by the blueprint']"), "a compact table says the type alone");
    }

    // Why: a shortened type must still be found: the whole of it is on hover, and the cell is marked so a reader knows
    // to look. A type with nothing to shorten carries no mark, or every cell would promise more than it holds.
    [TestMethod]
    public void AShortenedType_HoldsTheWholeOnHover_AndIsMarked()
    {
        // Given / When
        var map = Render<SchemaType>(parameters => parameters.Add(type => type.Text, "map of string").Add(type => type.Brief, true));
        var plain = Render<SchemaType>(parameters => parameters.Add(type => type.Text, "string").Add(type => type.Brief, true));

        // Then
        var cell = map.Find(".mud-typography");
        Assert.AreEqual("map", cell.TextContent.Trim());
        Assert.AreEqual("map of string", cell.GetAttribute("title"));
        Assert.Contains("underline dotted", cell.GetAttribute("style") ?? string.Empty);
        Assert.IsNull(plain.Find(".mud-typography").GetAttribute("title"));
    }

    // Why: an output block declares no type, so a module's output reads "any" on its version. On an instance's page the
    // type its tool reported at the last apply says what the value is; the version's own type, where it has one, stays.
    [TestMethod]
    public void AnOutputsReportedType_IsReadWhereItsVersionDeclaresNone()
    {
        // Given
        IOutputDefinitionFields Output(string name, string? type) => Stub.Of<IOutputDefinitionFields>(new
        {
            Name = name,
            TypeSchema = type,
            Source = Stub.ForShape<IOutputDefinitionFields, IOwnOutputFields>("Source", new { Sensitive = false })
        });

        // When
        var table = Render<OutputsTable>(parameters => parameters
            .Add(outputs => outputs.Outputs, [Output("endpoint", null), Output("port", """{"type":"integer"}""")])
            .Add(outputs => outputs.ReportedTypes, new Dictionary<string, string>
            {
                ["endpoint"] = """{"type":"string"}""",
                ["port"] = """{"type":"number"}"""
            }));

        // Then
        var types = table.FindAll("tbody tr").Select(row => row.Children[1].TextContent.Trim()).ToList();
        Assert.AreSequenceEqual(["string", "integer"], types);
    }

    // Why: a map's value opened into its entries, but a list's read as one line of JSON, and a subnet list's last id fell
    // past the cell's edge.
    [TestMethod]
    public void AListOutputsValue_ReadsAsItsItems_EachByItsPlace()
    {
        // Given
        var subnets = Stub.Of<IOutputDefinitionFields>(new
        {
            Name = "private_subnet_ids",
            TypeSchema = (string?)null,
            Source = Stub.ForShape<IOutputDefinitionFields, IOwnOutputFields>("Source", new { Sensitive = false })
        });

        // When
        var table = Render<OutputsTable>(parameters => parameters
            .Add(outputs => outputs.Outputs, [subnets])
            .Add(outputs => outputs.Values, new Dictionary<string, string?>
            {
                ["private_subnet_ids"] = """["subnet-5282625c","subnet-56ddaa19"]"""
            }));

        // Then
        var rows = table.FindAll("tbody tr");
        Assert.HasCount(3, rows);
        Assert.AreEqual("2 items", rows[0].Children[^1].TextContent.Trim());
        Assert.AreSequenceEqual(
            [("#1", "subnet-5282625c"), ("#2", "subnet-56ddaa19")],
            [.. rows.Skip(1).Select(row => (row.QuerySelector("code")!.TextContent, row.QuerySelector(".schema-value-code")!.TextContent))]);
    }

    // ── What a tool was applied with, and what differs now ──

    private static IInputDefinitionFields Plain(string name, string type, string? defaultJson = null) =>
        Stub.Of<IInputDefinitionFields>(new
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Order = 0,
            Required = false,
            TypeSchema = $$"""{"type":"{{type}}"}""",
            DeclaredDefault = defaultJson,
            Providers = (IReadOnlyList<string>)["Spec"]
        });

    /// <summary>An instance's inputs as its page reads them: what it was applied with, and now where any differ.</summary>
    private IRenderedComponent<InputsTable> Applied(
        IReadOnlyList<IInputDefinitionFields> inputs, string applied, string? now, Dictionary<string, string> changes) =>
        Render<InputsTable>(parameters => parameters
            .Add(table => table.Inputs, inputs)
            .Add(table => table.Supplied, applied)
            .Add(table => table.Resolved, applied)
            .Add(table => table.ResolvedInValue, true)
            .Add(table => table.Sources, System.Text.Json.Nodes.JsonNode.Parse(applied)!.AsObject()
                .ToDictionary(value => value.Key, _ => new ValueSource(ValueSource.SetHere)))
            .Add(table => table.ValueLabel, "Applied with")
            .Add(table => table.NotGiven, "not given")
            .Add(table => table.Compared, now)
            .Add(table => table.Changes, changes));

    private static AngleSharp.Dom.IElement Row(IRenderedComponent<InputsTable> table, string name) =>
        table.FindAll("tbody tr").Single(row => row.Children[0].TextContent.Contains(name, StringComparison.Ordinal));

    // Why: a value the same on both sides written twice hides the one that is not among them. Only an input that
    // differs reads in the Now column, its row marked with how; an input not given says so, rather than reading as
    // what the blueprint answers there.
    [TestMethod]
    public void WhatWasApplied_BesideNow_ReadsOnlyTheInputsThatDiffer_TheirRowsMarked()
    {
        // When
        var table = Applied(
            [Plain("size", "string"), Plain("replicas", "number"), Plain("zone", "string")],
            """{"size":"small","replicas":2}""",
            """{"size":"small","replicas":3}""",
            new Dictionary<string, string> { ["replicas"] = "changed" });

        // Then
        var headings = table.FindAll("thead th").Select(heading => heading.TextContent.Trim()).ToList();
        Assert.AreSequenceEqual(["Name", "Type", "Applied with", "Now"], headings);

        var replicas = Row(table, "replicas");
        Assert.Contains("contract-changed", replicas.ClassName ?? "");
        Assert.Contains("changed", replicas.Children[0].TextContent);
        Assert.AreEqual("2", replicas.Children[2].TextContent.Trim());
        Assert.AreEqual("3", replicas.Children[3].TextContent.Trim());

        var size = Row(table, "size");
        Assert.DoesNotContain("contract-changed", size.ClassName ?? "");
        Assert.AreEqual(string.Empty, size.Children[3].TextContent.Trim());

        Assert.AreEqual("not given", Row(table, "zone").Children[2].TextContent.Trim());
    }

    // Why: an input applied and not given now falls back to its default, which is what a deploy would apply; read
    // as empty, the reader could not tell it from an input that is the same.
    [TestMethod]
    public void AnInputNotGivenNow_ReadsAsTheDefaultThatWouldStand_ElseAsNotGiven()
    {
        // When
        var table = Applied(
            [Plain("region", "string", "\"eu-west-1\""), Plain("tier", "string")],
            """{"region":"us-east-1","tier":"gold"}""",
            "{}",
            new Dictionary<string, string> { ["region"] = "removed", ["tier"] = "removed" });

        // Then
        Assert.Contains("eu-west-1", Row(table, "region").Children[3].TextContent);
        Assert.Contains("default", Row(table, "region").Children[3].TextContent);
        Assert.AreEqual("not given", Row(table, "tier").Children[3].TextContent.Trim());
    }
}
