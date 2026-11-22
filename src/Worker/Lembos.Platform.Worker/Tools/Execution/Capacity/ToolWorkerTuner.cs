using Temporalio.Worker.Tuning;

namespace Lembos.Platform.Worker.Tools.Execution.Capacity;

/// <summary>
/// The tuner that an execution queue's worker uses. Activities go through step admission. Everything else gets fixed
/// slots.
/// </summary>
/// <remarks>
/// Workflow tasks and local activities on these queues are bookkeeping: seconds of work that holds no tool. So they
/// keep generous fixed counts. The activity slots are the tool steps. They go through the shared supplier so that the
/// two tool queues draw on one ceiling.
/// </remarks>
internal static class ToolWorkerTuner
{
    public static WorkerTuner For(ToolSlotSupplier steps) =>
        new(
            workflowTaskSlotSupplier: new FixedSizeSlotSupplier(32),
            activityTaskSlotSupplier: steps,
            localActivitySlotSupplier: new FixedSizeSlotSupplier(8),
            nexusTaskSlotSupplier: new FixedSizeSlotSupplier(8));
}
