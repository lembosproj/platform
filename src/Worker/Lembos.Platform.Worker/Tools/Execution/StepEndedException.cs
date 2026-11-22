namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// The step a tool's work was about to start has already ended, or its group was asked to stop. The work ends there
/// and changes nothing more; it is not a failure (ADR012).
/// </summary>
/// <remarks>
/// A person ends a group's steps while no step runs. A cancel ends them all at once, and a rejection at the policy step
/// cancels the steps after it. The worker learns of it only when it reads the group or starts the next step. So this
/// exception carries that news out of the phase, past the bookkeeping that would otherwise log it and go on.
/// </remarks>
/// <param name="message">Why the work ended, for the workflow's own history.</param>
internal sealed class StepEndedException(string message) : Exception(message);
