namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// Work that failed after it found something worth keeping: an apply that changed some resources before it stopped.
/// The step fails with <see cref="Report"/> as well as the reason, so a reader sees how far the work got.
/// </summary>
internal sealed class FailedStepException(string message, StepReport report) : Exception(message)
{
    public StepReport Report { get; } = report;
}
