namespace Lembos.Platform.Worker.Workflows;

/// <summary>One step of the attempt being run, as every report on it names it.</summary>
/// <param name="GroupExecutionId">What the step's group did in this attempt: the aggregate a report moves.</param>
public sealed record WorkflowStep(Guid WorkflowId, int Attempt, Guid GroupExecutionId, string GroupKey, string StepKey);

/// <summary>A step ended without its work, and why.</summary>
public sealed record PassedStep(WorkflowStep Step, string Reason);
