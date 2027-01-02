using System.Text.Json;
using HotChocolate.Execution;
using Lembos.Core.Authorization;
using Lembos.Mcp.Tools;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.GraphQL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>The queries the MCP server's tools send, asked of the schema that answers them (ADR009).</summary>
[TestClass]
public class ReadToolQueryTests
{
    // Why: a tool is generated from the schema's text, and only the API can say whether its query is valid and within
    // what one query may cost. A tool that is not would be offered, and refused every time an agent called it.
    [TestMethod]
    public async Task EveryToolsQueryIsOneTheApiAccepts()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddAuthorization();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();
        await using var services = builder.Services.BuildServiceProvider();
        var api = await services.GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(cancellationToken: TestContext.CancellationToken);

        var tools = ReadToolCatalog.FromPublishedSchema().All;
        // Every permission there is, and not only those a query itself names: some guard a field inside an answer.
        var everything = typeof(PermissionNames).GetFields()
            .Select(field => (string)field.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
        List<string> refused = [];

        foreach (var tool in tools)
        {
            var arguments = tool.Arguments.Select(argument => argument.Name.Value).ToList();
            var request = OperationRequestBuilder.New()
                .SetDocument(tool.Document(arguments, everything))
                .SetVariableValues(tool.InputSchema.GetProperty("properties").EnumerateObject()
                    .Where(argument => arguments.Contains(argument.Name))
                    .ToDictionary(argument => argument.Name, argument => Example(argument.Value)))
                .ValidateCost()
                .Build();

            var result = (await api.ExecuteAsync(request, TestContext.CancellationToken)).ExpectOperationResult();

            // Without a cost the query was never checked against the limit, and the test would pass on nothing.
            if (result.Errors.Count is 0 && !result.Extensions.ContainsKey("operationCost"))
                refused.Add($"{tool.Name}: no cost was worked out.");

            refused.AddRange(result.Errors.Select(error => $"{tool.Name}: {error.Message}"));
        }

        Assert.IsEmpty(refused, string.Join(Environment.NewLine, refused));
    }

    public TestContext TestContext { get; set; } = null!;

    /// <summary>A value the tool's own schema accepts, the largest where it names one: the most a call can cost.</summary>
    private static object? Example(JsonElement argument)
    {
        if (argument.TryGetProperty("enum", out var accepted))
            return accepted[0].GetString();

        return argument.GetProperty("type").GetString() switch
        {
            "integer" => argument.TryGetProperty("maximum", out var most) ? most.GetInt32() : 1,
            "boolean" => true,
            "array" => new List<object?> { Example(argument.GetProperty("items")) },
            _ when !argument.TryGetProperty("format", out _) => "text",
            _ when argument.GetProperty("format").GetString() is "uuid" => Guid.NewGuid().ToString(),
            _ => "2026-01-01T00:00:00Z"
        };
    }
}
