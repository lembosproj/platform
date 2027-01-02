using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Mcp.Tools;

namespace Lembos.Mcp.Tests;

/// <summary>What a call sends, and what an agent reads back.</summary>
[TestClass]
public class ReadToolCallTests
{
    private const string Schema =
        """
        type Query {
          thing(id: UUID!): Thing @authorize(policy: "permission:things:read")
          thingByName(name: String!): Thing @authorize(policy: "permission:things:read")
          things(search: String, first: Int, after: String): ThingsConnection @authorize(policy: "permission:things:read")
          count: Int! @authorize(policy: "permission:things:read")
          tags: [String!]! @authorize(policy: "permission:things:read")
          report: Report @authorize(policy: "permission:things:read")
        }
        type ThingsConnection { nodes: [Thing!] pageInfo: PageInfo! totalCount: Int! }
        type PageInfo { hasNextPage: Boolean! endCursor: String }
        type Thing { id: UUID! name: String! text: String notes: [Note!]! }
        type Note { text: String! }
        interface Report { at: String! }
        type Counted implements Report { at: String! result: Int! }
        type Written implements Report { at: String! result: String! }
        scalar UUID
        """;

    private static readonly HashSet<string> Permissions = ["things:read"];

    // ── Lists ──

    [TestMethod]
    public async Task AListAnswersWithItsTotalItsRowsAndWhereToReadOn()
    {
        var api = new Api("""{"data":{"things":{"totalCount":40,"pageInfo":{"hasNextPage":true,"endCursor":"c25"},"nodes":[{"id":"1","name":"a"}]}}}""");

        var answer = await CallAsync("things", """{"search":"a"}""", api);

        Assert.AreEqual("""{"total":40,"rows":[{"id":"1","name":"a"}],"next":"c25"}""", answer.Content.ToJsonString());
        Assert.AreEqual("""{"search":"a","first":25}""", api.Variables!.ToJsonString());
    }

    [TestMethod]
    public async Task TheLastPage_HasNoNext()
    {
        var api = new Api("""{"data":{"things":{"totalCount":1,"pageInfo":{"hasNextPage":false,"endCursor":"c1"},"nodes":[]}}}""");

        var answer = await CallAsync("things", "{}", api);

        Assert.IsNull(answer.Content["next"]);
    }

    // Why: the API answers some lists whole. An agent reads every list one way, and none of them fills its context.
    [TestMethod]
    public async Task AListTheApiAnswersWhole_IsPagedToo()
    {
        var api = new Api($$$"""{"data":{"tags":{{{JsonSerializer.Serialize(Enumerable.Range(0, 30).Select(each => $"t{each}"))}}} } }""");

        var first = await CallAsync("tags", "{}", api);
        var second = await CallAsync("tags", $$"""{"after":"{{first.Content["next"]}}"}""", api);

        Assert.AreEqual(30, first.Content["total"]!.GetValue<int>());
        Assert.HasCount(25, first.Content["rows"]!.AsArray());
        Assert.HasCount(5, second.Content["rows"]!.AsArray());
        Assert.AreEqual("t25", second.Content["rows"]![0]!.GetValue<string>());
        Assert.IsNull(second.Content["next"]);
    }

    // Why: some queries answer with one number, such as how many notifications are unread.
    [TestMethod]
    public async Task ANumberAlone_IsAnAnswer()
    {
        var answer = await CallAsync("count", "{}", new Api("""{"data":{"count":3}}"""));

        Assert.AreEqual("""{"value":3}""", answer.Content.ToJsonString());
    }

    // ── What is cut, and said to be ──

    [TestMethod]
    public async Task ALongListOrTextInside_IsCut_AndSaysHowMuchWasLeftOut()
    {
        var notes = string.Join(",", Enumerable.Range(0, 60).Select(_ => $$"""{"text":"{{new string('n', 4_100)}}"}"""));
        var api = new Api($$$"""{"data":{"thing":{"id":"1","name":"a","text":"{{{new string('t', 50_001)}}}","notes":[{{{notes}}}] } } }""");

        var answer = (await CallAsync("thing", """{"id":"1"}""", api)).Content;

        Assert.HasCount(50, answer["notes"]!.AsArray());
        Assert.AreEqual(10, answer["notesLeftOut"]!.GetValue<int>());
        Assert.AreEqual(100, answer["notes"]![0]!["textCharactersLeftOut"]!.GetValue<int>());
        Assert.AreEqual(50_000, answer["text"]!.GetValue<string>().Length);
        Assert.AreEqual(1, answer["textCharactersLeftOut"]!.GetValue<int>());
    }

    [TestMethod]
    public async Task AFieldAskedForUnderAnotherName_ComesBackUnderItsOwn()
    {
        var api = new Api("""{"data":{"report":{"__typename":"Counted","at":"now","result__Counted":3}}}""");

        var answer = await CallAsync("report", "{}", api);

        Assert.AreEqual("""{"__typename":"Counted","at":"now","result":3}""", answer.Content.ToJsonString());
    }

    // ── Refusals, as data ──

    [TestMethod]
    [DataRow("thing", "{}", "id", "required")]
    [DataRow("thing", """{"id":"1","nam":"a"}""", "nam", "no such argument")]
    [DataRow("things", """{"first":51}""", "first", "1 to 50")]
    [DataRow("tags", """{"after":"c25"}""", "after", "not a next cursor")]
    public async Task AWrongArgument_IsRefusedByName_WithoutAskingTheApi(
        string tool, string arguments, string field, string message)
    {
        var api = new Api("{}");

        var answer = await CallAsync(tool, arguments, api);

        Assert.IsTrue(answer.IsRefusal);
        Assert.AreEqual(field, answer.Content["problems"]![0]!["field"]!.GetValue<string>());
        Assert.Contains(message, answer.Content["problems"]![0]!["message"]!.GetValue<string>());
        Assert.IsNull(api.Variables, "The API was asked.");
    }

    [TestMethod]
    public async Task ARefusalOfTheApi_KeepsItsCodeAndWhenToAskAgain()
    {
        var api = new Api("""{"errors":[{"message":"Try again in 20 seconds.","path":["thing"],"extensions":{"code":"RATE_LIMITED","retryAfter":20}}]}""");

        var answer = await CallAsync("thing", """{"id":"1"}""", api);

        Assert.IsTrue(answer.IsRefusal);
        Assert.AreEqual(
            """{"problems":[{"code":"RATE_LIMITED","message":"Try again in 20 seconds.","retryAfter":20}]}""",
            answer.Content.ToJsonString());
    }

    // Why: the API answers one way for what does not exist and what this person may not read (ADR006). The tool must
    // not read as a fault, or an agent tries again.
    [TestMethod]
    public async Task NothingFound_IsAnAnswer()
    {
        var answer = await CallAsync("thing", """{"id":"1"}""", new Api("""{"data":{"thing":null}}"""));

        Assert.IsFalse(answer.IsRefusal);
        Assert.IsFalse(answer.Content["found"]!.GetValue<bool>());
    }

    // Why: people say "cart-service" and not "checkout/cart-service". Told only that there is none, an agent may answer
    // that it does not exist.
    [TestMethod]
    [DataRow("cart-service", true)]
    [DataRow("checkout/cart-service", false)]
    public async Task AShortNameThatFindsNothing_LeadsToTheSearch(string name, bool toTheSearch)
    {
        var answer = await CallAsync(
            "thingByName", $$"""{"name":"{{name}}"}""", new Api("""{"data":{"thingByName":null}}"""));

        Assert.AreEqual(toTheSearch, answer.Content["message"]!.GetValue<string>().Contains("The tool things finds it"));
    }

    // Why: a part that could not be read looks like an empty value unless the answer says so.
    [TestMethod]
    public async Task APartThatCouldNotBeRead_IsNamedBesideTheRest()
    {
        var api = new Api("""{"data":{"thing":{"id":"1","name":"a","text":null,"notes":[]}},"errors":[{"message":"No.","path":["thing","text"],"extensions":{"code":"FORBIDDEN"}}]}""");

        var answer = await CallAsync("thing", """{"id":"1"}""", api);

        Assert.IsFalse(answer.IsRefusal);
        Assert.AreEqual("text", answer.Content["problems"]![0]!["at"]!.GetValue<string>());
    }

    public TestContext TestContext { get; set; } = null!;

    private Task<ReadToolAnswer> CallAsync(string tool, string arguments, Api api) => ReadToolCall.RunAsync(
        ReadToolCatalog.From(Schema).Find(tool, Permissions)!,
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!,
        Permissions,
        api,
        TestContext.CancellationToken);

    private sealed class Api(string response) : IPublicApi
    {
        public JsonObject? Variables { get; private set; }

        public Task<JsonElement> QueryAsync(string document, JsonObject variables, CancellationToken cancellationToken)
        {
            Variables = variables;
            return Task.FromResult(JsonElement.Parse(response));
        }
    }
}
