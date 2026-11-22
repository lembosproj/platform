using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.WorkflowTriggers.Tests;

/// <summary>A meter factory, since the tests want the telemetry constructed but not collected.</summary>
internal sealed class TestMeterFactory : IMeterFactory
{
    private readonly List<Meter> _meters = [];

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(options);
        _meters.Add(meter);
        return meter;
    }

    public void Dispose()
    {
        foreach (var meter in _meters)
            meter.Dispose();
    }
}

/// <summary>The trigger table in memory, recording what the dispatcher did to it.</summary>
internal sealed class FakeWorkflowTriggerStore : IWorkflowTriggerStore
{
    private readonly List<WorkflowTrigger> _claimable = [];

    public List<Guid> Completed { get; } = [];

    public List<(Guid Id, TimeSpan RetryAfter, string Error)> Deferred { get; } = [];

    public void Add(WorkflowTrigger trigger) => _claimable.Add(trigger);

    public Task<IReadOnlyList<WorkflowTrigger>> ClaimAsync(
        int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var claimed = _claimable.Take(batchSize).ToList();
        _claimable.RemoveRange(0, claimed.Count);

        return Task.FromResult<IReadOnlyList<WorkflowTrigger>>(claimed);
    }

    public Task CompleteAsync(Guid triggerId, CancellationToken cancellationToken)
    {
        Completed.Add(triggerId);
        return Task.CompletedTask;
    }

    public Task DeferAsync(Guid triggerId, TimeSpan retryAfter, string error, CancellationToken cancellationToken)
    {
        Deferred.Add((triggerId, retryAfter, error));
        return Task.CompletedTask;
    }

    public Task<WorkflowTriggerSnapshot> SnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new WorkflowTriggerSnapshot(_claimable.Count, TimeSpan.Zero));
}

/// <summary>A starter whose outcome each test chooses.</summary>
internal sealed class FakeWorkflowStarter(Func<WorkflowTrigger, WorkflowStartOutcome> behaviour) : IWorkflowStarter
{
    public List<(string WorkflowId, string TaskQueue, object Argument)> Starts { get; } = [];

    public Task<WorkflowStartOutcome> StartAsync(
        WorkflowTrigger trigger, string taskQueue, object argument, CancellationToken cancellationToken)
    {
        Starts.Add((trigger.WorkflowId, taskQueue, argument));
        return Task.FromResult(behaviour(trigger));
    }
}

/// <summary>The workflow argument the tests serialize.</summary>
internal sealed record TestRequest(Guid SubjectId);

internal static class TestTrigger
{
    /// <summary>A trigger carrying a <see cref="TestRequest"/>, ready to dispatch.</summary>
    /// <summary>
    /// A trigger carrying a <see cref="TestRequest"/>.
    /// </summary>
    /// <param name="createdAt">
    /// Supplied by any test that also fakes the clock. A trigger is claimable when its lease has expired and
    /// a new one's lease is its creation time, so a row stamped from the wall clock while the store reads a
    /// fake one is claimable or not depending on the time of day the suite happens to run.
    /// </param>
    public static WorkflowTrigger Create(
        string partitionKey = "user-1",
        string? correlationId = null,
        DateTimeOffset? createdAt = null) =>
        WorkflowTrigger.Create(
            partitionKey: partitionKey,
            workflowType: "TestWorkflow",
            workflowIdPrefix: "test",
            taskQueue: "test-queue",
            argument: new TestRequest(Guid.CreateVersion7()),
            correlationId: correlationId,
            createdAt: createdAt);
}

internal static class TestDispatcher
{
    /// <summary>A dispatcher wired to <paramref name="store"/> and <paramref name="starter"/>.</summary>
    public static WorkflowTriggerDispatcher Create(
        IWorkflowTriggerStore store,
        IWorkflowStarter starter,
        WorkflowTriggerOptions? options = null,
        IWorkflowTriggerBackoff? backoff = null,
        params ILocalTriggerHandler[] handlers)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => store);

        foreach (var handler in handlers)
            services.AddScoped(_ => handler);

        return new WorkflowTriggerDispatcher(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            starter,
            options ?? new WorkflowTriggerOptions(),
            backoff ?? new FixedBackoff(TimeSpan.FromSeconds(7)),
            new WorkflowTriggerTelemetry(new TestMeterFactory()),
            NullLogger<WorkflowTriggerDispatcher>.Instance);
    }
}

internal sealed class FixedBackoff(TimeSpan delay) : IWorkflowTriggerBackoff
{
    public TimeSpan RetryAfter(int attempts) => delay;
}

/// <summary>A handler for <c>TestWorkflow</c> that records what it was handed, or throws.</summary>
internal sealed class FakeLocalTriggerHandler(Exception? failure = null) : ILocalTriggerHandler
{
    public List<object> Handled { get; } = [];

    public string WorkflowType => "TestWorkflow";

    public Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        if (failure is not null)
            throw failure;

        Handled.Add(argument);
        return Task.CompletedTask;
    }
}
