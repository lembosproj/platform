using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Mcp.Tools;

namespace Lembos.Mcp.Tests;

/// <summary>The tools the published schema generates, and whom each is offered to.</summary>
[TestClass]
public class ReadToolCatalogTests
{
    private static readonly ReadToolCatalog Published = ReadToolCatalog.FromPublishedSchema();

    // Why: a short name that finds nothing sends the agent to this tool. A wrong one would send it nowhere.
    [TestMethod]
    public void WhatIsReadByName_IsSearchedWithItsOwnList()
    {
        var searched = Published.All.Where(tool => tool.Name.EndsWith("ByName", StringComparison.Ordinal))
            .Select(tool => $"{tool.Name}: {tool.SearchedWith ?? "nothing"}").Order(StringComparer.Ordinal);

        Assert.AreSequenceEqual(
            [
                "apiByName: apis",
                "blueprintByName: blueprints",
                "businessDomainByName: businessDomains",
                "componentByName: components",
                "environmentByName: environments",
                "executionTargetByName: executionTargets",
                "policyByName: policies",
                "releaseByName: nothing",
                "resourceByName: resources",
                "softwareSystemByName: softwareSystems"
            ],
            searched);
    }

    // Why: an agent changes nothing (ADR006). The API refuses a change too, but a tool that is always refused is an
    // invitation to keep trying.
    [TestMethod]
    public void NoChangeIsATool()
    {
        var schema = PublicSchema.Load();
        var changes = schema.FieldsOf("Mutation").Select(change => change.Name.Value).ToHashSet();

        Assert.IsNotEmpty(changes);
        Assert.IsEmpty(Published.All.Where(tool => changes.Contains(tool.Name)).Select(tool => tool.Name));
        Assert.HasCount(schema.Queries.Count, Published.All);
    }

    // Why: a query without a permission would be offered to everybody.
    [TestMethod]
    public void EveryToolNamesAPermissionThePlatformKnows()
    {
        var unknown = Published.All
            .Where(tool => tool.Permissions.Count is 0 || tool.Permissions.Any(permission => !Known.Contains(permission)))
            .Select(tool => tool.Name);

        Assert.IsEmpty(unknown);
    }

    // Why: the schema writes a closed set into the description. One written another way would reach an agent as free
    // text, and it would learn the accepted values from refusals.
    [TestMethod]
    public void NoClosedSetIsLeftInADescription()
    {
        var left = Published.All
            .Where(tool => tool.InputSchema.GetRawText().Contains("ne of: ", StringComparison.Ordinal))
            .Select(tool => tool.Name);

        Assert.IsEmpty(left);
    }

    [TestMethod]
    public void WhatAnAgentStartsWith_IsThere()
    {
        string[] first = ["componentOverview", "resourceOverview", "searchDocumentation", "documentationPageText"];

        foreach (var name in first)
            Assert.IsNotNull(Published.Find(name, Known), name);
    }

    [TestMethod]
    public void AToolIsOfferedOnlyToWhoMayCallIt()
    {
        HashSet<string> permissions = [PermissionNames.CatalogComponentsRead];

        var offered = Published.OfferedTo(permissions);

        Assert.Contains("component", offered.Select(tool => tool.Name));
        Assert.DoesNotContain("policies", offered.Select(tool => tool.Name));
        Assert.IsNull(Published.Find("policies", permissions));
        Assert.IsEmpty(Published.OfferedTo(new HashSet<string>()));
    }

    // Why: a client keeps the list it was given, and a model's prompt cache holds only while the list stays the same.
    [TestMethod]
    public void ToolsComeInOneOrder()
    {
        var names = Published.All.Select(tool => tool.Name).ToList();

        Assert.AreSequenceEqual(names.Order(StringComparer.Ordinal), names);
    }

    [TestMethod]
    public void AnArgumentSaysWhatItAccepts()
    {
        var inputs = Published.Find("apis", Known)!.InputSchema;
        var properties = inputs.GetProperty("properties");

        Assert.Contains("production", Strings(properties.GetProperty("lifecycle").GetProperty("enum")));
        Assert.AreEqual(ReadTool.DefaultRows, properties.GetProperty("first").GetProperty("default").GetInt32());
        Assert.AreEqual(ReadTool.MaxRows, properties.GetProperty("first").GetProperty("maximum").GetInt32());
        Assert.IsFalse(properties.TryGetProperty("last", out _), "A list is read forwards only.");
        Assert.IsFalse(inputs.GetProperty("additionalProperties").GetBoolean());
    }

    // ── What a tool asks for ──

    private const string Schema =
        """
        type Query {
          thing(id: UUID!): Thing @authorize(policy: "permission:things:read")
          things(first: Int, after: String, last: Int, before: String): ThingsConnection @authorize(policy: "permission:things:read")
          owner(id: UUID!): Owner @authorize(policy: "permission:owners:read")
          report: Report @authorize(policy: "permission:things:read")
        }
        type ThingsConnection { nodes: [Thing!] pageInfo: PageInfo! totalCount: Int! }
        type PageInfo { hasNextPage: Boolean! endCursor: String }
        type Thing {
          id: UUID!
          name: String!
          owner: Owner @authorize(policy: "permission:owners:read")
          parent: Thing
          notes: [Note!]!
          history(first: Int!): [Note!]!
        }
        type Note { text: String! }
        type Owner { id: UUID! name: String! email: String! }
        interface Report { at: String! }
        type Counted implements Report { at: String! result: Int! }
        type Written implements Report { at: String! result: String! }
        scalar UUID
        """;

    private static readonly HashSet<string> Things = ["things:read"];
    private static readonly HashSet<string> Both = ["things:read", "owners:read"];

    [TestMethod]
    public void WhatAToolOfItsOwnReads_ComesAsItsIdAndName()
    {
        Assert.AreEqual(
            "query Mcp_thing($id: UUID!) { thing(id: $id) { id name owner { id name } parent { id name } notes { text } } }",
            Document("thing", ["id"], Both));
    }

    // Why: one field the person may not read would refuse the whole answer, or come back as a problem every time.
    [TestMethod]
    public void AFieldThePersonMayNotRead_IsNotAskedFor()
    {
        Assert.DoesNotContain("owner", Document("thing", ["id"], Things));
    }

    [TestMethod]
    public void ARow_IsShort()
    {
        Assert.AreEqual(
            "query Mcp_things($first: Int) { things(first: $first) "
            + "{ totalCount pageInfo { hasNextPage endCursor } nodes { id name } } }",
            Document("things", ["first"], Both));
    }

    // Why: GraphQL refuses a query that reads one name as two types, even where no object has both.
    [TestMethod]
    public void OneNameOfTwoTypes_IsReadUnderTwoNames()
    {
        Assert.AreEqual(
            "query Mcp_report { report { __typename at ... on Counted { result__Counted: result } "
            + "... on Written { result__Written: result } } }",
            Document("report", [], Both));
    }

    private static string Document(string tool, string[] arguments, IReadOnlySet<string> permissions) =>
        ReadToolCatalog.From(Schema).Find(tool, permissions)!.Document(arguments, permissions);

    private static IEnumerable<string?> Strings(JsonElement values) =>
        values.EnumerateArray().Select(value => value.GetString());

    private static readonly HashSet<string> Known =
        typeof(PermissionNames).GetFields()
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
}
