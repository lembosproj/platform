using Microsoft.Extensions.Logging;

namespace Lembos.WorkflowTriggers.Tests;

[TestClass]
public class WorkflowTriggerDispatcherTests
{
    // Why: the row's whole meaning is "Temporal has not been told". Once it has, keeping the row would start
    // the workflow again on the next pass — and only Temporal's duplicate rejection would stop it, which is a
    // safety net rather than a design.
    [TestMethod]
    public async Task Dispatch_WhenTheWorkflowStarts_DeletesTheTrigger()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = TestTrigger.Create();
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);

        // When
        await TestDispatcher.Create(store, starter).RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreSequenceEqual([trigger.Id], store.Completed);
        Assert.IsEmpty(store.Deferred);
    }

    // Why: this is the crash-recovery path, not an error. A dispatcher that started the workflow and died
    // before deleting the row retries with the same workflow id — derived from the row — and Temporal reports
    // the duplicate. Treating that as a failure would leave the row retrying forever against a workflow that
    // is already running.
    [TestMethod]
    public async Task Dispatch_WhenTheWorkflowWasAlreadyStarted_DeletesTheTrigger()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = TestTrigger.Create();
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.AlreadyStarted);

        // When
        await TestDispatcher.Create(store, starter).RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreSequenceEqual([trigger.Id], store.Completed);
        Assert.IsEmpty(store.Deferred);
    }

    // Why: the single guarantee this whole mechanism exists to make. A trigger that cannot be started is
    // durable — it is deferred, never removed — because the alternative is silently losing work that was
    // committed on the promise it would happen.
    [TestMethod]
    public async Task Dispatch_WhenTheStartFails_KeepsTheTriggerAndDefersIt()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = TestTrigger.Create();
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => throw new InvalidOperationException("temporal is down"));

        // When
        await TestDispatcher.Create(store, starter, backoff: new FixedBackoff(TimeSpan.FromSeconds(7)))
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.IsEmpty(store.Completed, "a failed start must never delete the trigger");
        Assert.HasCount(1, store.Deferred);
        Assert.AreEqual(trigger.Id, store.Deferred[0].Id);
        Assert.AreEqual(TimeSpan.FromSeconds(7), store.Deferred[0].RetryAfter);
        Assert.Contains("temporal is down", store.Deferred[0].Error);
    }

    // Why: a payload whose type no longer resolves is a deployment problem, not a reason to drop the work.
    // The obvious implementation — let it throw out of the pass — would abandon every other trigger in the
    // batch as well.
    [TestMethod]
    public async Task Dispatch_WhenThePayloadTypeCannotBeLoaded_DefersRatherThanThrowing()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = WorkflowTrigger.FromPayload(
            partitionKey: "user-1",
            workflowType: "TestWorkflow",
            workflowIdPrefix: "test",
            taskQueue: "test-queue",
            payload: "{}",
            payloadType: "Some.Type.That, Was.Renamed");
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);

        // When
        await TestDispatcher.Create(store, starter).RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.IsEmpty(store.Completed);
        Assert.HasCount(1, store.Deferred);
        Assert.IsEmpty(starter.Starts, "nothing should have been started");
    }

    // Why: the trigger stores the queue rather than resolving it, so that a rename cannot strand pending
    // rows. The suffix is the one thing allowed to change it, and only so an integration harness can point
    // its dispatcher at its own worker.
    [TestMethod]
    public async Task Dispatch_WithATaskQueueSuffix_StartsOnTheSuffixedQueue()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        store.Add(TestTrigger.Create());

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);
        var options = new WorkflowTriggerOptions { TaskQueueSuffix = "-run42" };

        // When
        await TestDispatcher.Create(store, starter, options)
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreEqual("test-queue-run42", starter.Starts.Single().TaskQueue);
    }

    // Why: one failing trigger must not hold up the others sharing its batch — they are, by construction,
    // for different aggregates, so nothing connects their fates.
    [TestMethod]
    public async Task Dispatch_WhenOneTriggerFails_StillDispatchesTheRest()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var failing = TestTrigger.Create("user-1");
        var succeeding = TestTrigger.Create("user-2");
        store.Add(failing);
        store.Add(succeeding);

        var starter = new FakeWorkflowStarter(trigger => trigger.Id == failing.Id
            ? throw new InvalidOperationException("nope")
            : WorkflowStartOutcome.Started);

        // When
        await TestDispatcher.Create(store, starter).RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreSequenceEqual([succeeding.Id], store.Completed);
        Assert.AreEqual(failing.Id, store.Deferred.Single().Id);
    }

    // Why: every install starts its services before Temporal answers, so the seed's first triggers fail once and
    // start on the next try. Logged as errors, each install began with a page of them, and a real failure looked
    // the same as that noise. An argument no retry can read is never that noise.
    [TestMethod]
    [DataRow(1, true, LogLevel.Warning, DisplayName = "The first failure, while Temporal starts")]
    [DataRow(3, true, LogLevel.Warning, DisplayName = "The third, about half a minute in")]
    [DataRow(4, true, LogLevel.Error, DisplayName = "The fourth: past a restart")]
    [DataRow(1, false, LogLevel.Error, DisplayName = "An argument this process cannot read")]
    public void AFailedStart_IsAWarningWhileARetryShouldMendIt_AndAnErrorAfter(int attempts, bool readable, LogLevel expected) =>
        Assert.AreEqual(expected, WorkflowTriggerDispatcher.FailureLevel(attempts, readable));

    public required TestContext TestContext { get; set; }
}

[TestClass]
public class WorkflowTriggerTests
{
    // Why: the workflow id being derived from the row id is what makes a retried dispatch a duplicate rather
    // than a second execution. If these ever come apart, at-least-once dispatch silently becomes
    // at-least-once *execution*.
    [TestMethod]
    public void Create_DerivesTheWorkflowIdFromTheRowId()
    {
        // When
        var trigger = TestTrigger.Create();

        // Then
        Assert.AreEqual($"test-{trigger.Id}", trigger.WorkflowId);
    }

    // Why: a run's workflows are named by the run so a cancellation can address them. The id is taken as
    // given — and the dispatcher rejects duplicates, so a second row naming it finds the first workflow.
    [TestMethod]
    public void Create_TakesAnExplicitWorkflowIdAsGiven()
    {
        // When
        var trigger = WorkflowTrigger.Create(
            "partition", "Workflow", "test", "queue", new object(),
            workflowId: "run-plan-1");

        // Then
        Assert.AreEqual("run-plan-1", trigger.WorkflowId);
    }

    // Why: "claimable" is expressed as an expired lease rather than as a nullable column, so a brand new row
    // has to look expired from the moment it is written or it would never be picked up.
    [TestMethod]
    public void Create_LeavesTheTriggerImmediatelyClaimable()
    {
        // When
        var trigger = TestTrigger.Create();

        // Then
        Assert.AreEqual(trigger.CreatedAt, trigger.LeasedUntil);
        Assert.AreEqual(0, trigger.Attempts);
    }
}

[TestClass]
public class ExponentialWorkflowTriggerBackoffTests
{
    // Why: uncapped exponential backoff eventually schedules a retry beyond any horizon anyone is watching,
    // which turns a failing trigger into an abandoned one without anything saying so.
    [TestMethod]
    public void RetryAfter_IsCappedAtTheMaximum()
    {
        // Given
        var backoff = new ExponentialWorkflowTriggerBackoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5));

        // Then
        Assert.AreEqual(TimeSpan.FromSeconds(5), backoff.RetryAfter(1));
        Assert.AreEqual(TimeSpan.FromSeconds(10), backoff.RetryAfter(2));
        Assert.AreEqual(TimeSpan.FromSeconds(20), backoff.RetryAfter(3));
        Assert.AreEqual(TimeSpan.FromMinutes(5), backoff.RetryAfter(20));

        // And the shift that would overflow a naive implementation.
        Assert.AreEqual(TimeSpan.FromMinutes(5), backoff.RetryAfter(int.MaxValue));
    }

    // Why: ADR015. A trigger whose work is this service deciding what comes next is done here, with the row's
    // guarantees intact — and Temporal is never asked.
    [TestMethod]
    public async Task Dispatch_WhenAHandlerHereTakesTheType_RunsItAndDeletesTheTrigger()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = TestTrigger.Create();
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);
        var handler = new FakeLocalTriggerHandler();

        // When
        await TestDispatcher.Create(store, starter, handlers: handler)
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.IsInstanceOfType<TestRequest>(handler.Handled.Single());
        Assert.IsEmpty(starter.Starts);
        Assert.AreSequenceEqual([trigger.Id], store.Completed);
    }

    // Why: a row can still be pending while an upgrade is rolled out. If its enums were stored as numbers, a
    // renumbered enum would start the workflow with a different member than the one that was owed, and nothing
    // would fail.
    [TestMethod]
    public async Task Create_StoresAnEnumByName_AndTheDispatcherReadsItBack()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = WorkflowTrigger.Create("user-1", "TestWorkflow", "test", "test-queue", new TestToneRequest(TestTone.Loud));
        store.Add(trigger);

        var handler = new FakeLocalTriggerHandler();

        // When
        await TestDispatcher.Create(store, new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started), handlers: handler)
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreEqual("""{"Tone":"Loud"}""", trigger.Payload);
        Assert.AreEqual(new TestToneRequest(TestTone.Loud), handler.Handled.Single());
    }

    // Why: owed work is never dropped, whoever does it. A handler that fails leaves the row to be retried exactly as
    // a failed start would.
    [TestMethod]
    public async Task Dispatch_WhenAHandlerHereFails_DefersTheTrigger()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        var trigger = TestTrigger.Create();
        store.Add(trigger);

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);
        var handler = new FakeLocalTriggerHandler(new InvalidOperationException("the database went away"));

        // When
        await TestDispatcher.Create(store, starter, handlers: handler)
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.IsEmpty(store.Completed);
        Assert.AreEqual(trigger.Id, store.Deferred.Single().Id);
        Assert.Contains("the database went away", store.Deferred.Single().Error);
    }

    // Why: a handler for one type must not swallow another's work.
    [TestMethod]
    public async Task Dispatch_WhenNoHandlerTakesTheType_StartsTheWorkflow()
    {
        // Given
        var store = new FakeWorkflowTriggerStore();
        store.Add(TestTrigger.Create());

        var starter = new FakeWorkflowStarter(_ => WorkflowStartOutcome.Started);
        var elsewhere = new OtherTypeHandler();

        // When
        await TestDispatcher.Create(store, starter, handlers: elsewhere)
            .RunPassAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.HasCount(1, starter.Starts);
    }

    private sealed class OtherTypeHandler : ILocalTriggerHandler
    {
        public string WorkflowType => "SomethingElse";

        public Task HandleAsync(object argument, CancellationToken cancellationToken) =>
            throw new AssertFailedException("A handler for another type was run.");
    }

    public TestContext TestContext { get; set; } = null!;
}

internal enum TestTone
{
    Quiet = 1,
    Loud = 2
}

internal sealed record TestToneRequest(TestTone Tone);
