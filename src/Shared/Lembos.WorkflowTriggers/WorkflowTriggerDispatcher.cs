using System.Diagnostics;
using System.Text.Json;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// Claims owed triggers and starts the workflows they name.
/// </summary>
/// <remarks>
/// It runs in the service that owns the table, rather than in a process of its own. A separate deployable would
/// need credentials to another service's database, and ADR007 keeps Workers away from exactly that. It is
/// registered as a plain hosted service with no dependency on the web pipeline. So a deployment that wants
/// dispatch isolated runs the same image, with <see cref="WorkflowTriggerOptions.Enabled"/> off in the API
/// replicas and on in a separate set.
/// <para>
/// It is a poller here, not a Temporal schedule, although every other recurring job in this platform uses a
/// schedule. Elsewhere a timer is ruled out because it stops with the process, runs twice across replicas, and
/// leaves no record. None of that applies here. This poller reads a local table, so it cannot run anywhere else.
/// <see cref="IWorkflowTriggerStore.ClaimAsync"/> exists to prevent two replicas taking the same row. And an
/// empty table is the record that it ran.
/// </para>
/// </remarks>
internal sealed class WorkflowTriggerDispatcher(
    IServiceScopeFactory scopeFactory,
    IWorkflowStarter starter,
    WorkflowTriggerOptions options,
    IWorkflowTriggerBackoff backoff,
    WorkflowTriggerTelemetry telemetry,
    ILogger<WorkflowTriggerDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (TemporalExtensions.IsTemporalWorkDisabled)
        {
            logger.LogInformation(
                "Temporal work is disabled for this host; workflow triggers will be written but not "
                + "dispatched.");
            return;
        }

        logger.LogInformation(
            "Dispatching workflow triggers every {PollInterval} in batches of {BatchSize}.",
            options.PollInterval, options.BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            var claimed = 0;

            try
            {
                claimed = await RunPassAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // The pass failed, not a trigger — the database was unreachable, most likely. Nothing was
                // deleted, every claimed row's lease expires on its own, and the next pass picks them all up.
                // Swallowed rather than rethrown because a BackgroundService that throws stops for good, and
                // a dispatcher that stops for good is the silent failure this whole design is trying not to
                // have.
                logger.LogError(exception, "A workflow trigger dispatch pass failed; retrying.");
            }

            // A full batch means there is probably more waiting, so the next pass goes straight round. Only
            // an idle dispatcher waits.
            if (claimed >= options.BatchSize)
                continue;

            try
            {
                await Task.Delay(options.PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One claim-start-delete pass. Internal so a test can drive it without a host.</summary>
    /// <remarks>
    /// The two statements that the pass runs for itself run with instrumentation suppressed. They are not
    /// events. The claim runs once per <see cref="WorkflowTriggerOptions.PollInterval"/> in every replica, whether
    /// or not anything is owed. If it were traced, it would fill the trace store with a root span per second per
    /// process, each saying that nothing happened. That is the same noise, with the same answer, as the health
    /// probes that are filtered out of the ASP.NET Core traces. Suppression covers only those two calls rather
    /// than the whole source, so the statements that a dispatch actually runs still appear, under the span that
    /// owns them.
    /// </remarks>
    internal async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowTriggerStore>();

        IReadOnlyList<WorkflowTrigger> claimed;

        using (SuppressInstrumentationScope.Begin())
            claimed = await store.ClaimAsync(options.BatchSize, options.LeaseDuration, cancellationToken);

        foreach (var trigger in claimed)
            await DispatchAsync(store, trigger, cancellationToken);

        // Backlog is a gauge, and the query that reads it says nothing a trace of it would add.
        WorkflowTriggerSnapshot snapshot;

        using (SuppressInstrumentationScope.Begin())
            snapshot = await store.SnapshotAsync(cancellationToken);

        telemetry.Observe(snapshot);

        return claimed.Count;
    }

    private async Task DispatchAsync(
        IWorkflowTriggerStore store,
        WorkflowTrigger trigger,
        CancellationToken cancellationToken)
    {
        using var activity = StartSpan(trigger);
        object? argument = null;

        try
        {
            argument = Materialize(trigger);

            // Work this service does itself — see ILocalTriggerHandler. Its own scope, so it commits through a
            // unit of work of its own rather than the one holding the claim.
            if (await HandleLocallyAsync(trigger, argument, cancellationToken))
            {
                await store.CompleteAsync(trigger.Id, cancellationToken);

                telemetry.Started(trigger);
                activity?.SetStatus(ActivityStatusCode.Ok);

                logger.LogInformation(
                    "Handled {WorkflowType} in-process after {Attempts} attempt(s).",
                    trigger.WorkflowType, trigger.Attempts);
                return;
            }

            var taskQueue = options.TaskQueueSuffix is { Length: > 0 } suffix
                ? trigger.TaskQueue + suffix
                : trigger.TaskQueue;

            var outcome = await starter.StartAsync(trigger, taskQueue, argument, cancellationToken);

            // Deleted on both outcomes. The row's whole meaning is "Temporal has not been told", and it has
            // now been told either way.
            await store.CompleteAsync(trigger.Id, cancellationToken);

            telemetry.Started(trigger);
            activity?.SetStatus(ActivityStatusCode.Ok);

            logger.LogInformation(
                "{Outcome} {WorkflowType} as {WorkflowId} on {TaskQueue} after {Attempts} attempt(s).",
                outcome, trigger.WorkflowType, trigger.WorkflowId, taskQueue, trigger.Attempts);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down. The lease expires and another pass, here or on another replica, claims it.
            throw;
        }
        catch (Exception exception)
        {
            var retryAfter = backoff.RetryAfter(trigger.Attempts);

            await store.DeferAsync(trigger.Id, retryAfter, exception.ToString(), CancellationToken.None);

            telemetry.Failed(trigger);
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);

            logger.Log(
                FailureLevel(trigger.Attempts, readable: argument is not null),
                exception,
                "Failed to start {WorkflowType} as {WorkflowId} (attempt {Attempts}); retrying in "
                + "{RetryAfter}. The trigger is kept — owed work is never dropped.",
                trigger.WorkflowType, trigger.WorkflowId, trigger.Attempts, retryAfter);
        }
    }

    /// <summary>How loud a failed start is logged.</summary>
    /// <remarks>
    /// A warning for a trigger's first few failures. Temporal still starting, as it is on every install, or
    /// restarting, fails them, and the next try nearly always starts the workflow: logged as errors, every install
    /// began with a page of them. An error once the failures go on past about half a minute of tries, and at once for
    /// an argument this process cannot read, which no retry mends. A trigger owed for long also fires the chart's
    /// alert.
    /// </remarks>
    internal static LogLevel FailureLevel(int attempts, bool readable) =>
        readable && attempts <= QuietAttempts ? LogLevel.Warning : LogLevel.Error;

    /// <summary>The tries a trigger fails quietly: 5, 10 and 20 seconds apart with the default backoff.</summary>
    private const int QuietAttempts = 3;

    /// <returns>Whether a handler in this process took the trigger.</returns>
    private async Task<bool> HandleLocallyAsync(
        WorkflowTrigger trigger,
        object argument,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var handler = scope.ServiceProvider.GetServices<ILocalTriggerHandler>()
            .FirstOrDefault(candidate => string.Equals(
                candidate.WorkflowType, trigger.WorkflowType, StringComparison.Ordinal));

        if (handler is null)
            return false;

        await handler.HandleAsync(argument, cancellationToken);
        return true;
    }

    /// <summary>
    /// Opens the dispatch span under the trace that owed the work.
    /// </summary>
    /// <remarks>
    /// The request that caused this work finished long ago, and its activity is gone. So the only way the start
    /// joins that request is the trace id that the row carries. Without it, a sync is two unrelated traces: one
    /// ends at a commit and one begins at a workflow. Then "what happened to that invitation" has no single answer.
    /// </remarks>
    private static Activity? StartSpan(WorkflowTrigger trigger)
    {
        var name = $"dispatch {trigger.WorkflowType}";

        var activity = trigger.CorrelationId is { Length: > 0 } correlationId
            && ActivityTraceId.CreateFromString(correlationId) is var traceId
            && traceId != default
                ? WorkflowTriggerTelemetry.ActivitySource.StartActivity(
                    name,
                    ActivityKind.Producer,
                    new ActivityContext(traceId, ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded))
                : WorkflowTriggerTelemetry.ActivitySource.StartActivity(name, ActivityKind.Producer);

        activity?.SetTag("workflow.type", trigger.WorkflowType);
        activity?.SetTag("workflow.id", trigger.WorkflowId);
        activity?.SetTag("workflow.task_queue", trigger.TaskQueue);
        activity?.SetTag("trigger.attempts", trigger.Attempts);

        return activity;
    }

    /// <summary>
    /// Rebuilds the workflow's argument, so Temporal's own converter serializes it.
    /// </summary>
    /// <remarks>
    /// Handing Temporal the stored JSON as a string would work, but it would be wrong. The workflow would receive
    /// a string to parse rather than the record it declares. The payload in the workflow's history would no longer
    /// match what a typed start produces. So whether the same workflow could be replayed would depend on how it
    /// was started.
    /// </remarks>
    private static object Materialize(WorkflowTrigger trigger)
    {
        var type = Type.GetType(trigger.PayloadType)
            ?? throw new InvalidOperationException(
                $"Trigger {trigger.Id} names the argument type '{trigger.PayloadType}', which this process "
                + "cannot load. The type was renamed or moved after the trigger was written; the row is kept "
                + "and will keep failing until the name resolves again.");

        return JsonSerializer.Deserialize(trigger.Payload, type, WorkflowTrigger.ArgumentJson)
            ?? throw new InvalidOperationException(
                $"Trigger {trigger.Id} carries a payload that deserialized to null for '{type.Name}'.");
    }
}
