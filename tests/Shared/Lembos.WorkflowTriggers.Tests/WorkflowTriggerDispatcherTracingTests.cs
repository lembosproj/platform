using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Lembos.WorkflowTriggers.Tests;

/// <summary>What a pass is allowed to put in the trace store.</summary>
[TestClass]
public class WorkflowTriggerDispatcherTracingTests
{
    // Why: an idle pass is not an event. It runs once a poll interval in every replica, and a database span
    // per pass buries the traces of the requests somebody actually made under a wall of "claimed nothing".
    [TestMethod]
    public async Task RunPass_WhenNothingIsOwed_TracesNothing()
    {
        // Given
        using var traces = new TestTracing();
        var store = new TracingWorkflowTriggerStore(new FakeWorkflowTriggerStore());

        // When
        await TestDispatcher.Create(store, new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started))
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreSequenceEqual(["claim", "snapshot"], store.Calls);
        Assert.AreSequenceEqual([], store.Traced);
    }

    // Why: suppression is held around the pass's own two queries and nothing else, so a dispatch is still a
    // trace — with the statements it runs underneath the span that ran them.
    [TestMethod]
    public async Task RunPass_WhenATriggerIsDispatched_TracesTheStartAndItsQueries()
    {
        // Given
        using var traces = new TestTracing();
        var inner = new FakeWorkflowTriggerStore();
        inner.Add(TestTrigger.Create());
        var store = new TracingWorkflowTriggerStore(inner);

        // When
        await TestDispatcher.Create(store, new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started))
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreSequenceEqual(["complete"], store.Traced);
        Assert.AreEqual("dispatch TestWorkflow", store.Parents["complete"]);
    }

    public required TestContext TestContext { get; set; }
}

/// <summary>A tracer provider for the duration of a test, sampling everything the dispatcher can emit.</summary>
internal sealed class TestTracing : IDisposable
{
    private readonly TracerProvider _provider = Sdk.CreateTracerProviderBuilder()
        .SetSampler(new AlwaysOnSampler())
        .AddSource(TracingWorkflowTriggerStore.ActivitySourceName)
        .AddSource(WorkflowTriggerTelemetry.MeterName)
        .Build()!;

    public void Dispose() => _provider.Dispose();
}

/// <summary>
/// The store, opening a span per call the way a database provider does.
/// </summary>
/// <remarks>
/// It records which calls got one: under suppression <see cref="ActivitySource.StartActivity(string,
/// ActivityKind)"/> returns null, which is exactly what the dispatcher is arranging for its polling queries
/// and exactly what it must not arrange for anything else.
/// </remarks>
internal sealed class TracingWorkflowTriggerStore(IWorkflowTriggerStore inner) : IWorkflowTriggerStore
{
    public const string ActivitySourceName = "Lembos.WorkflowTriggers.Tests.Db";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    /// <summary>Every call the dispatcher made, traced or not.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The calls that produced a span.</summary>
    public List<string> Traced { get; } = [];

    /// <summary>The span each traced call hung under, so nesting is assertable.</summary>
    public Dictionary<string, string?> Parents { get; } = [];

    public async Task<IReadOnlyList<WorkflowTrigger>> ClaimAsync(
        int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        using (Record("claim"))
            return await inner.ClaimAsync(batchSize, leaseDuration, cancellationToken);
    }

    public async Task CompleteAsync(Guid triggerId, CancellationToken cancellationToken)
    {
        using (Record("complete"))
            await inner.CompleteAsync(triggerId, cancellationToken);
    }

    public async Task DeferAsync(
        Guid triggerId, TimeSpan retryAfter, string error, CancellationToken cancellationToken)
    {
        using (Record("defer"))
            await inner.DeferAsync(triggerId, retryAfter, error, cancellationToken);
    }

    public async Task<WorkflowTriggerSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        using (Record("snapshot"))
            return await inner.SnapshotAsync(cancellationToken);
    }

    private Activity? Record(string call)
    {
        Calls.Add(call);

        var activity = Source.StartActivity($"db {call}", ActivityKind.Client);

        if (activity is null)
            return null;

        Traced.Add(call);
        Parents[call] = activity.Parent?.DisplayName;

        return activity;
    }
}
