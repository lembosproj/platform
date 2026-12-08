using HotChocolate.Execution;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.GraphQL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>A value with one shape per type, on the way in: one member per case, exactly one set (ADR009).</summary>
[TestClass]
public class OneOfInputTests
{
    private const string Mutation = """
        mutation {
          setEnvironmentDraftInput(input: {
            id: "01a1eed7-0000-7000-8000-000000000001"
            versionId: "01a1eed7-0000-7000-8000-000000000002"
            inputName: "region"
            values: [{ name: "region", expression: EXPRESSION }]
          }) { environment { id } }
        }
        """;

    // Why: the directive is set in the GraphQL project, apart from the record it marks. Lost there, a caller could send
    // a literal and a template at once and learn which was kept only from the mapping's refusal, if it reached one.
    [TestMethod]
    public async Task TwoMembersOfAnExpression_AreRefusedByTheSchema()
    {
        var executor = await ExecutorAsync();

        var result = await executor.ExecuteAsync(
            Mutation.Replace("EXPRESSION", """{ literal: "\"eu-west-1\"", template: "{{ environment.name }}" }"""),
            TestContext.CancellationToken);

        var errors = result.ExpectOperationResult().Errors ?? [];
        Assert.IsTrue(
            errors.Any(error => error.Message.Contains("OneOf", StringComparison.OrdinalIgnoreCase)),
            $"Expected a @oneOf refusal, got: {string.Join("; ", errors.Select(error => error.Message))}");
    }

    // Why: the same document with one member must pass the schema, or the refusal above would say nothing about @oneOf.
    // What happens after validation needs a host this test does not build, so only the schema's answer is read.
    [TestMethod]
    public async Task OneMemberOfAReference_PassesTheSchema()
    {
        var executor = await ExecutorAsync();

        var result = await executor.ExecuteAsync(
            Mutation.Replace("EXPRESSION", """{ reference: { environmentOutput: "region" } }"""),
            TestContext.CancellationToken);

        var errors = result.ExpectOperationResult().Errors ?? [];
        Assert.IsFalse(
            errors.Any(error => error.Message.Contains("OneOf", StringComparison.OrdinalIgnoreCase)),
            $"A single member was refused as @oneOf: {string.Join("; ", errors.Select(error => error.Message))}");
    }

    public TestContext TestContext { get; set; } = null!;

    private static async Task<IRequestExecutor> ExecutorAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddLogging();
        builder.Services.AddAuthorization();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();

        return await builder.Build().Services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync();
    }
}
