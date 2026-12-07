namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// One step of a group's execution that a tool's work is recorded against, and the moves that record it (ADR012,
/// ADR013).
/// </summary>
/// <remarks>
/// <b>It separates when a step moves from which mutation moves it.</b> <see cref="ToolStepRecorder"/> decides when to
/// move a step, what to truncate and what to do when a write fails. This interface makes the write. So the bookkeeping
/// is tested without an Orchestrator, and the tools need not know the group's mutations.
/// <para>
/// Every move carries the whole of what it sets. The Orchestrator leaves a step unchanged when it is already where a
/// move would put it. This is what makes a redelivery safe.
/// </para>
/// </remarks>
internal interface IStepRecorder
{
    /// <summary>
    /// What the step's live output is published under: the group's execution a reader watches.
    /// </summary>
    Guid LogId { get; }

    /// <summary>What the output is kept against: the step's execution in this attempt.</summary>
    Guid StepId { get; }

    /// <summary>The step's key in its group, such as <c>init</c>, <c>plan</c> or <c>apply</c>.</summary>
    string Key { get; }

    /// <summary>
    /// Which attempt at the step its output is counted under. When a worker goes away, the next attempt numbers its
    /// chunks apart from the ones that an earlier attempt left in the store.
    /// </summary>
    int Attempt { get; }

    /// <summary>Says the step has begun, which is what opens its live transcript for everybody watching.</summary>
    Task StartAsync(CancellationToken ct);

    /// <summary>Ends the step with what its work did, which seals the transcript the store kept while it ran.</summary>
    /// <param name="transcript">The tool's own account, kept only where nothing reached the store while it ran.</param>
    /// <param name="report">What the step reports beyond having been done, for a record that keeps it.</param>
    Task CompleteAsync(string transcript, StepReport? report, CancellationToken ct);

    /// <param name="error">The reason alone, which is shown beside the step.</param>
    /// <param name="output">What it printed by then, kept only where nothing reached the store.</param>
    /// <param name="report">
    /// What the step found before it failed, for a record that keeps it: how far an apply got.
    /// </param>
    Task FailAsync(string error, string output, StepReport? report, CancellationToken ct);

    /// <summary>Ends a step a cancellation stopped, with what stopped it and what it printed by then.</summary>
    /// <param name="killed">
    /// Whether the tool ignored its interrupt and was killed, so what it left behind is not known.
    /// </param>
    Task CancelAsync(string note, string output, bool killed, CancellationToken ct);

    /// <summary>
    /// Puts back a step whose worker went away while it ran, so that the step is tried again at
    /// <paramref name="retryAt"/>. What it printed stays in the store, ahead of the next attempt's output.
    /// </summary>
    Task InterruptAsync(DateTimeOffset retryAt, CancellationToken ct);
}
