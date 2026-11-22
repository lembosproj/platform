using Lembos.Core.Authorization;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>
/// One Temporal worker this host runs: the task queue it polls, the service account it runs as, and the registrations
/// it composes onto it.
/// </summary>
/// <remarks>
/// This host serves several unrelated workflow families (ADR007). The three members are decided together in one place,
/// because a queue name spelled at two call sites lets a worker poll a queue that nothing routes to, with no error
/// anywhere. Each queue's work runs as its own service account, so a worker that deploys components does not get the
/// directory sync's right to archive people only because it shares the process.
/// <para>
/// A workflow's or a tool's <c>Hosting</c> folder holds its registration: its workflows, activities, clients and
/// schedules. A worker composes the registrations of what runs on its queue, so which queue a piece of work runs on,
/// and with what authority, is read in one class.
/// </para>
/// </remarks>
internal interface IQueueWorker
{
    /// <summary>
    /// The queue this worker polls, and the queue whatever starts its workflows must name.
    /// </summary>
    /// <remarks>
    /// A constant rather than a setting, because both ends of a queue have to agree and one end is often in another
    /// process. Environments are separated by their own Temporal namespace instead.
    /// </remarks>
    string TaskQueue { get; }

    BuiltInServiceAccount ServiceAccount { get; }

    /// <summary>
    /// Composes the registrations this worker serves, and sets the queue's own concurrency and admission.
    /// </summary>
    void Register(QueueWorkerContext context);
}
