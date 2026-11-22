using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// One owed workflow start, written in the same transaction as the change that owes it.
/// </summary>
/// <remarks>
/// The durable handoff that ADR007 describes. The row says <em>start this workflow, with this argument, on this
/// queue</em>. The dispatcher claims it and deletes it as soon as Temporal accepts it.
/// <para>
/// It is deliberately <b>not</b> an outbox row. It carries no business payload beyond what the workflow needs to
/// find its aggregate, and nothing subscribes to it. It exists only between the commit and the start. So it never
/// becomes a second durable record of what happened that could disagree with Temporal's record.
/// </para>
/// <para>
/// There is no status column, and that is the design rather than an omission: a row exists <i>if and only
/// if</i> work is owed. A status would add states, such as "dispatched" and "failed", that outlive the work.
/// They would need their own cleanup job, and that is the outbox this platform does not want.
/// </para>
/// </remarks>
public sealed class WorkflowTrigger
{
    /// <summary>EF's constructor.</summary>
    private WorkflowTrigger()
    {
        WorkflowType = null!;
        WorkflowId = null!;
        TaskQueue = null!;
        PartitionKey = null!;
        Payload = null!;
        PayloadType = null!;
    }

    private WorkflowTrigger(
        Guid id,
        string partitionKey,
        string workflowType,
        string workflowId,
        string taskQueue,
        string payload,
        string payloadType,
        string? correlationId,
        DateTimeOffset createdAt,
        DateTimeOffset? notBefore)
    {
        Id = id;
        PartitionKey = partitionKey;
        WorkflowType = workflowType;
        WorkflowId = workflowId;
        TaskQueue = taskQueue;
        Payload = payload;
        PayloadType = payloadType;
        CorrelationId = correlationId;
        CreatedAt = createdAt;

        // Claimable immediately. The dispatcher's predicate is "lease has expired", so a brand new row is
        // expressed as one whose lease expired at the moment it was created — one column instead of a
        // nullable second one, and no branch in the claim.
        //
        // Or not before a time: the same column read forward. A row whose lease runs out at noon is a start owed
        // at noon — which is what a failed start's retry delay already was, given a reason of its own.
        LeasedUntil = notBefore is { } at && at > createdAt ? at : createdAt;
    }

    /// <summary>
    /// The row's identity, and the suffix of <see cref="WorkflowId"/>.
    /// </summary>
    /// <remarks>
    /// Created inside the transaction that owes the work. That makes the workflow id stable across every retry.
    /// A dispatcher that started the workflow and died before deleting the row retries with the same id, and
    /// Temporal rejects it as a duplicate. So dispatch that happens at least once becomes execution that happens
    /// exactly once, without a deduplication table anywhere.
    /// <para>
    /// Version 7, so the key is also the write order that the dispatcher sorts by. The order follows the
    /// millisecond in which a row was created, and is arbitrary within that millisecond. That does not matter
    /// here. Two triggers for one partition written in the same millisecond came from one transaction. The
    /// workflows they name converge on the current state, so both ask for the same thing.
    /// </para>
    /// </remarks>
    public Guid Id { get; private set; }

    /// <summary>
    /// The aggregate this trigger is about. It is the ordering key.
    /// </summary>
    /// <remarks>
    /// The dispatcher claims only the oldest row per partition. So triggers for one user start in the order they
    /// were written, while triggers for different users go ahead in parallel. A string rather than a
    /// <see cref="Guid"/>, because not every partition is an aggregate id: a role's permission change is about a
    /// role, and whatever else eventually needs ordering will not have asked first.
    /// </remarks>
    public string PartitionKey { get; private set; }

    /// <summary>The Temporal workflow type name. Started untyped, so no workflow class is shared.</summary>
    public string WorkflowType { get; private set; }

    /// <summary>
    /// Derived from <see cref="Id"/>, unless <see cref="Create"/> was given a workflow id. See the remarks on Id.
    /// </summary>
    public string WorkflowId { get; private set; }

    /// <summary>
    /// The queue to start on, stored rather than resolved at dispatch time.
    /// </summary>
    /// <remarks>
    /// Otherwise, a queue rename between the write and the dispatch would leave every pending row on a queue that
    /// nothing polls. There would be no error, no workflow, and nothing to show which of the two names was meant.
    /// </remarks>
    public string TaskQueue { get; private set; }

    /// <summary>The workflow's single argument, serialized with <see cref="ArgumentJson"/>.</summary>
    public string Payload { get; private set; }

    /// <summary>How <see cref="Payload"/> is written and read back.</summary>
    /// <remarks>
    /// Enums by name, as in Temporal's payloads (ADR007). A row can still be pending while an upgrade is rolled
    /// out. If enums were numbers, a renumbered enum would start the row's workflow with a different member than
    /// the one that was owed, and nothing would fail. Numbers are refused on read for the same reason.
    /// </remarks>
    public static JsonSerializerOptions ArgumentJson { get; } = new()
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    /// <summary>
    /// The argument's assembly-qualified CLR type name.
    /// </summary>
    /// <remarks>
    /// Assembly-qualified rather than the <c>FullName</c> that the audit log stores, because this name is
    /// resolved rather than only read. The dispatcher rebuilds the argument to hand Temporal a typed object, so
    /// Temporal's data converter produces the same payload as a typed start would.
    /// </remarks>
    public string PayloadType { get; private set; }

    /// <summary>
    /// The trace that owed this work, so the eventual start joins the request that caused it.
    /// </summary>
    /// <remarks>
    /// Stored rather than taken from the current activity at dispatch. The dispatcher runs on its own, maybe
    /// minutes later and outside any request, so this column is the only place where the causing trace still
    /// exists. Null when nothing was listening for traces, as in the audit log.
    /// </remarks>
    public string? CorrelationId { get; private set; }

    /// <summary>When the work became owed.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>How many times a dispatcher has claimed this row.</summary>
    public int Attempts { get; private set; }

    /// <summary>
    /// The claim's expiry: a row is claimable when this is in the past.
    /// </summary>
    /// <remarks>
    /// A lease rather than a held row lock, so no network call happens inside a transaction. ADR007's "commit
    /// first" step exists to respect that constraint. The lease is also the backoff: a failed start moves the
    /// expiry to the retry time, and the expiry <em>is</em> the retry.
    /// </remarks>
    public DateTimeOffset LeasedUntil { get; private set; }

    /// <summary>Why the last attempt failed, for a human reading the table.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Creates a trigger. <paramref name="workflowIdPrefix"/> names the work; the row id makes it unique.
    /// </summary>
    /// <param name="argument">
    /// The workflow's single argument. Serialized here, with <see cref="ArgumentJson"/>, so no caller can write it
    /// another way, and its type is recorded as the dispatcher needs it.
    /// </param>
    /// <param name="workflowId">
    /// The workflow's id, when something else has to be able to find the workflow. An example is a group's
    /// workflow, which a cancellation addresses. The id must be as unique as the row would have made it. The
    /// dispatcher starts workflows with duplicates rejected, so a second trigger that names the same id finds the
    /// first workflow rather than starting another.
    /// </param>
    /// <param name="notBefore">
    /// The earliest time the work may start (ADR012). A row is claimed only after its lease ends. So a row created
    /// with a lease that ends later is a start owed at that time. Like any unclaimed row, it holds back every
    /// younger row of its partition. So work that must not wait behind it is written to a partition of its own.
    /// </param>
    public static WorkflowTrigger Create(
        string partitionKey,
        string workflowType,
        string workflowIdPrefix,
        string taskQueue,
        object argument,
        string? correlationId = null,
        DateTimeOffset? createdAt = null,
        string? workflowId = null,
        DateTimeOffset? notBefore = null)
    {
        ArgumentNullException.ThrowIfNull(argument);

        var type = argument.GetType();

        return FromPayload(
            partitionKey,
            workflowType,
            workflowIdPrefix,
            taskQueue,
            JsonSerializer.Serialize(argument, type, ArgumentJson),
            // Assembly-qualified, because the dispatcher resolves it rather than only reading it back.
            type.AssemblyQualifiedName!,
            correlationId,
            createdAt,
            workflowId,
            notBefore);
    }

    /// <summary>
    /// Creates a row with an already serialized payload, for tests of a payload that no argument would produce.
    /// </summary>
    internal static WorkflowTrigger FromPayload(
        string partitionKey,
        string workflowType,
        string workflowIdPrefix,
        string taskQueue,
        string payload,
        string payloadType,
        string? correlationId = null,
        DateTimeOffset? createdAt = null,
        string? workflowId = null,
        DateTimeOffset? notBefore = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowType);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowIdPrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadType);

        var id = Guid.CreateVersion7();

        return new WorkflowTrigger(
            id,
            partitionKey,
            workflowType,
            workflowId ?? $"{workflowIdPrefix}-{id}",
            taskQueue,
            payload,
            payloadType,
            correlationId,
            createdAt ?? DateTimeOffset.UtcNow,
            notBefore);
    }
}
