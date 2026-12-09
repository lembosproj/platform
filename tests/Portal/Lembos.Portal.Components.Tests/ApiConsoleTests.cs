using System.Net;
using System.Text;
using System.Text.Json;
using Lembos.Portal.Components.Reference;

namespace Lembos.Portal.Components.Tests;

/// <summary>The API reference's console: the query it starts from, what it refuses, and what it sends.</summary>
[TestClass]
public class ApiConsoleTests
{
    private static ApiField QueryField(string name) =>
        ApiSchema.Current.Find("Query")!.Fields.Single(field => field.Name == name);

    // ── The sample ──

    // Why: a sample for a list that asked for the default page would cost the person a large query on the first
    // click, against their own rate limits, to show the shape of one row.
    [TestMethod]
    public void AListsSample_AsksForOneSmallPage_AndSelectsItsNodesScalars()
    {
        // When
        var sample = ApiSampleQuery.For(QueryField("apis"), ApiSchema.Current);

        // Then
        Assert.Contains("apis(first: 5)", sample.Document);
        Assert.Contains("totalCount", sample.Document);
        Assert.Contains("nodes {", sample.Document);
        Assert.Contains("qualifiedName", sample.Document);
        Assert.IsNull(ApiConsoleRunner.Refusal(sample.Document, sample.Variables));
    }

    // Why: a required argument written in as a literal has to be found and edited inside the query; as a variable it
    // sits in the variables box, typed, where the person expects to fill it in.
    [TestMethod]
    public void ARequiredArgument_IsAVariable_WithAPlaceholderOfItsType()
    {
        // When
        var sample = ApiSampleQuery.For(QueryField("api"), ApiSchema.Current);

        // Then
        Assert.Contains("query Api($id: UUID!)", sample.Document);
        Assert.Contains("api(id: $id)", sample.Document);
        var variables = JsonDocument.Parse(sample.Variables).RootElement;
        Assert.AreEqual(Guid.Empty.ToString(), variables.GetProperty("id").GetString());
        Assert.IsNull(ApiConsoleRunner.Refusal(sample.Document, sample.Variables));
    }

    // Why: every root query is one click from the console. A sample the console itself refuses would be a button that
    // never works.
    [TestMethod]
    public void EveryRootQuerysSample_IsOneTheConsoleRuns()
    {
        var refused = ApiSchema.Current.Find("Query")!.Fields
            .Select(field => (field.Name, Refusal: ApiConsoleRunner.Refusal(
                ApiSampleQuery.For(field, ApiSchema.Current).Document,
                ApiSampleQuery.For(field, ApiSchema.Current).Variables)))
            .Where(result => result.Refusal is not null)
            .Select(result => $"{result.Name}: {result.Refusal}")
            .ToList();

        Assert.IsEmpty(refused, string.Join("\n", refused));
    }

    // ── The Portal's own queries ──

    // Why: an example is a query from one file whose fragments may live in others. Composed without one it does not
    // parse; composed with one it does not use, the API refuses it, as GraphQL forbids unused fragments. The files
    // hold non-ASCII text, which once shifted every definition after it.
    [TestMethod]
    public void EveryExample_CarriesExactlyTheFragmentsItUses_AndIsOneThePlaygroundRuns()
    {
        var broken = new List<string>();
        foreach (var example in ApiExamples.All)
        {
            var document = HotChocolate.Language.Utf8GraphQLParser.Parse(example.Document);
            var defined = document.Definitions.OfType<HotChocolate.Language.FragmentDefinitionNode>()
                .Select(fragment => fragment.Name.Value).ToList();
            var spread = Spreads(document).ToHashSet();

            if (defined.Count != defined.Distinct().Count() || !spread.SetEquals(defined))
                broken.Add($"{example.Name}: defines [{string.Join(", ", defined)}], spreads [{string.Join(", ", spread)}]");
            if (ApiConsoleRunner.Refusal(example.Document, example.Variables) is { } refusal)
                broken.Add($"{example.Name}: {refusal}");
        }

        Assert.IsGreaterThan(50, ApiExamples.All.Count);
        Assert.IsEmpty(broken, string.Join("\n", broken));
    }

    // Why: a field shaped for one of the Portal's screens is served but left out of the published contract, so the
    // playground's editor marks it as unknown. An example using one would teach a client to build on what is not
    // promised.
    [TestMethod]
    public void AQueryUsingAFieldShapedForThePortal_IsNotAnExample()
    {
        Assert.IsNull(ApiExamples.Find("CountActivity"));
        Assert.IsNotNull(ApiExamples.Find("GetApi"));
    }

    // Why: an example for a list run with the API's default page asks for up to fifty rows with everything a page
    // shows, against the person's own limits, on the first click.
    [TestMethod]
    public void AnExampleForAList_AsksForASmallPage()
    {
        var list = ApiExamples.All.FirstOrDefault(example => example.Document.Contains("$first: Int"));

        Assert.IsNotNull(list);
        Assert.AreEqual(5, JsonDocument.Parse(list.Variables).RootElement.GetProperty("first").GetInt32());
    }

    private static IEnumerable<string> Spreads(HotChocolate.Language.ISyntaxNode node) =>
        node.GetNodes().SelectMany(child => child is HotChocolate.Language.FragmentSpreadNode spread
            ? [spread.Name.Value, .. Spreads(child)]
            : Spreads(child));

    // ── Tabs ──

    // Why: "Try it" on the same query twice, or a reload of an address naming an example, would otherwise pile up
    // copies of one tab, each with its own half of the person's edits.
    [TestMethod]
    public void OpeningWhatIsAlreadyOpen_SwitchesToIt_AndTheCountIsCapped()
    {
        // Given
        var state = new ApiConsoleState();
        var first = state.Open("query Apis { apis { totalCount } }", "{}", "field:apis");
        state.Open("{ __typename }", "{}", startedFrom: null);

        // When
        var again = state.Open("query Apis { other }", "{}", "field:apis");

        // Then
        Assert.AreSame(first, again);
        Assert.AreEqual(first.Id, state.ActiveId);
        Assert.AreEqual("Apis", first.OperationName);

        for (var tab = 0; tab < ApiConsoleState.MaxTabs + 5; tab++)
            state.Open("{ __typename }", "{}", startedFrom: null);
        Assert.HasCount(ApiConsoleState.MaxTabs, state.Tabs);
    }

    // Why: the tabs are kept in the browser's storage, which whoever uses the browser next can read. A query is what
    // the person wrote; an answer is the platform's data, and must never be written there.
    [TestMethod]
    public void WhatIsKeptInTheBrowser_HoldsTheQueries_AndNeverTheAnswers()
    {
        // Given
        var state = new ApiConsoleState();
        var tab = state.Open("query Secret { users { totalCount } }", "{}", startedFrom: null);
        tab.Result = new ApiConsoleResult(200, "{\"data\":{\"users\":{\"totalCount\":6}}}", TimeSpan.Zero);

        // When
        var kept = JsonSerializer.Serialize(state);

        // Then
        Assert.Contains("query Secret", kept);
        Assert.DoesNotContain("totalCount\\\":6", kept);
        Assert.DoesNotContain("Result", kept);
    }

    [TestMethod]
    public void ClosingTheActiveTab_MakesItsNeighbourActive()
    {
        var state = new ApiConsoleState();
        var a = state.Open("query A { __typename }", "{}", null);
        var b = state.Open("query B { __typename }", "{}", null);

        state.Close(b.Id);

        Assert.AreEqual(a.Id, state.ActiveId);
    }

    // ── What it refuses ──

    // Why: the console sends what a person typed as that person. A mutation there would change the platform from a
    // box meant for trying reads, with none of the confirmation its own page asks for.
    [TestMethod]
    [DataRow("mutation { archiveApi(input: { id: \"x\" }) { api { id } } }", "Only queries run here")]
    [DataRow("subscription { __typename }", "Only queries run here")]
    [DataRow("query A { __typename } query B { __typename }", "one query at a time")]
    [DataRow("{ apis {", "does not parse")]
    [DataRow("fragment F on Api { id }", "Write a query")]
    public void ADocumentThatIsNotOneQuery_IsRefused_SayingWhy(string document, string reason)
    {
        Assert.Contains(reason, ApiConsoleRunner.Refusal(document, null) ?? "");
    }

    [TestMethod]
    [DataRow("[1, 2]", "one JSON object")]
    [DataRow("{ \"id\": ", "not valid JSON")]
    public void VariablesThatAreNotOneObject_AreRefused(string variables, string reason)
    {
        Assert.Contains(reason, ApiConsoleRunner.Refusal("{ __typename }", variables) ?? "");
    }

    // Why: a mutation's sample is copied to be run from a terminal. With an empty input and nothing selected but the
    // payload's name, the person would have to look up every required field and how refusals are read.
    [TestMethod]
    public void AMutationsSample_FillsItsRequiredInputs_AndReadsItsRefusals()
    {
        // Given
        var archive = ApiSchema.Current.Find("Mutation")!.Fields.Single(field => field.Name == "archiveBlueprint");

        // When
        var sample = ApiSampleQuery.For(archive, ApiSchema.Current, mutation: true);

        // Then
        Assert.StartsWith("mutation ArchiveBlueprint($input: ArchiveBlueprintInput!)", sample.Document);
        Assert.Contains("... on Error", sample.Document);
        var input = JsonDocument.Parse(sample.Variables).RootElement.GetProperty("input");
        Assert.AreEqual(Guid.Empty.ToString(), input.GetProperty("id").GetString());
        Assert.AreEqual("", input.GetProperty("reason").GetString());

        // A closed set's placeholder is a value the API accepts, from the "One of:" list in its description.
        var lifecycle = ApiSchema.Current.Find("Mutation")!.Fields.Single(field => field.Name == "changeApiLifecycle");
        var change = JsonDocument.Parse(ApiSampleQuery.For(lifecycle, ApiSchema.Current, mutation: true).Variables).RootElement;
        Assert.AreEqual("experimental", change.GetProperty("input").GetProperty("lifecycle").GetString());
        Assert.IsNull(HotChocolate.Language.Utf8GraphQLParser.Parse(sample.Document).Definitions.Count == 1 ? null : "more");
    }

    // ── Copy as cURL ──

    // Why: the command is pasted into a shell. A query or a variable with a single quote in it would end the quoted
    // body early, and the shell would run the rest of the text as a command.
    [TestMethod]
    public void TheCommandQuotesTheBodyForTheShell_AndLeavesTheTokenToThePerson()
    {
        // When
        var command = ApiCurl.For(
            "https://api.test/graphql",
            "mutation { archiveApi(input: { id: \"x\", reason: \"it's done\" }) { api { id } } }",
            """{ "note": "o'clock" }""");

        // Then
        Assert.StartsWith("curl -s https://api.test/graphql", command);
        Assert.Contains("Bearer $TOKEN", command);
        Assert.Contains("it'\\''s done", command);
        Assert.Contains("o'\\''clock", command);
        Assert.IsTrue(ApiCurl.RunsElsewhere("mutation { __typename }"));
        Assert.IsFalse(ApiCurl.RunsElsewhere("{ __typename }"));
    }

    // Why: variables the person has not finished are not valid JSON. Sent as they are, the copied command would fail
    // with an error about the request body rather than about their query.
    [TestMethod]
    public void VariablesThatAreNotOneObject_AreLeftOutOfTheCommand()
    {
        Assert.DoesNotContain("variables", ApiCurl.For(null, "{ __typename }", "{ \"id\": "));
        Assert.Contains("<api-address>", ApiCurl.For(null, "{ __typename }", null));
    }

    // ── What it sends ──

    // Why: the Orchestrator charges a query to the person only through the console's own client, which carries the
    // console's mark. Sent through any other client, it would be an unmetered request.
    [TestMethod]
    public async Task ARunSendsTheQueryAndVariables_ThroughTheConsolesClient_AndIndentsTheAnswer()
    {
        // Given
        var handler = new Recording("""{"data":{"api":null}}""");
        var runner = new ApiConsoleRunner(new Clients(handler));

        // When
        var result = await runner.RunAsync(
            "query Api($id: UUID!) { api(id: $id) { id } }", """{ "id": "x" }""", CancellationToken.None);

        // Then
        Assert.AreEqual(ApiConsoleRunner.ClientName, handler.ClientName);
        var sent = JsonDocument.Parse(handler.Body!).RootElement;
        Assert.Contains("api(id: $id)", sent.GetProperty("query").GetString()!);
        Assert.AreEqual("x", sent.GetProperty("variables").GetProperty("id").GetString());
        Assert.AreEqual(200, result.Status);
        Assert.Contains("\n", result.Body);
    }

    [TestMethod]
    public async Task ARefusedQuery_IsNeverSent()
    {
        var handler = new Recording("{}");
        var result = await new ApiConsoleRunner(new Clients(handler))
            .RunAsync("mutation { __typename }", null, CancellationToken.None);

        Assert.IsFalse(result.Sent);
        Assert.IsNull(handler.Body);
    }

    private sealed class Recording(string answer) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        public string? ClientName { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/graphql-response+json")
            };
        }
    }

    private sealed class Clients(Recording handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            handler.ClientName = name;
            return new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://orchestrator.test/graphql") };
        }
    }
}
