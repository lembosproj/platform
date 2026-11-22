using System.Diagnostics;
using HotChocolate.Execution;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.GraphQL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// What the schema's own span records, and what it must never record.
/// </summary>
/// <remarks>
/// ADR008 puts telemetry outermost because the outcome most worth recording is a refusal — a refused request
/// raises no domain event and opens no unit of work, so nothing else in the platform sees it. The pipeline's
/// <c>TelemetryBehavior</c> cannot see one here: a field refused by <c>@authorize</c> never reaches the
/// resolver, so it never dispatches. This is the span that covers that gap.
/// <para>
/// It comes with the hazard the behavior was careful about. Commands carry names, email addresses, vault
/// paths and raw configuration, and a GraphQL caller may inline every one of them in the document rather than
/// passing variables — so an instrumentation that records the document publishes exactly the personal data
/// ADR008 forbids. That is what the second test is for.
/// </para>
/// </remarks>
[TestClass]
public class SchemaTelemetryTests
{
    private const string Secret = "sensitive-value-that-must-not-be-traced";

    // Why: the whole reason the source is subscribed. A refusal that produces no span is a governance signal
    // nobody can see, which is the failure ADR008 names explicitly.
    [TestMethod]
    public async Task ARefusedOperationStillProducesASpan()
    {
        var (activities, executor) = await ListeningExecutorAsync();

        // No principal, so the field's permission policy refuses before any resolver runs.
        var result = await executor.ExecuteAsync("{ apis { totalCount } }", TestContext.CancellationToken);

        Assert.IsTrue(
            result.ExpectOperationResult().Errors?.Count > 0,
            "The query was expected to be refused.");
        Assert.IsNotEmpty(
            activities,
            "A refused operation produced no span, so the refusal is invisible to telemetry.");
    }

    // Why: a document is caller-supplied text and may inline anything a variable could carry. A test that a
    // command's name and email leave no trace already pins the behavior; this pins the transport above it.
    [TestMethod]
    public async Task NoSpanCarriesTheDocumentOrItsValues()
    {
        var (activities, executor) = await ListeningExecutorAsync();

        await executor.ExecuteAsync(
            $$"""{ apiByName(name: "{{Secret}}") { id } }""",
            TestContext.CancellationToken);

        var leaked = activities
            .SelectMany(activity => activity.Tags
                .Select(tag => $"{activity.OperationName}.{tag.Key}={tag.Value}")
                .Concat(activity.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name}.{t.Key}={t.Value}"))))
            .Where(recorded => recorded.Contains(Secret, StringComparison.Ordinal))
            .ToList();

        Assert.IsEmpty(
            leaked,
            $"A caller-supplied value reached the trace: {string.Join("; ", leaked)}");
    }

    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Composes the schema with a listener attached to its source, the way the host's OpenTelemetry
    /// registration attaches one.
    /// </summary>
    private static async Task<(List<Activity> Activities, IRequestExecutor Executor)> ListeningExecutorAsync()
    {
        var activities = new List<Activity>();

        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == GraphQL.DependencyInjection.ActivitySourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add
        };

        ActivitySource.AddActivityListener(listener);

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddLogging();
        builder.Services.AddAuthorization();
        builder.Services.AddOrchestratorApplication();
        builder.AddOrchestratorGraphQL();

        var host = builder.Build();

        return (activities, await host.Services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync());
    }
}
