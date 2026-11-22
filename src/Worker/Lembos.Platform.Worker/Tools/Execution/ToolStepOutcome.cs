namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>What one phase of a tool's work produced, and what is recorded against its step.</summary>
/// <param name="Transcript">What the phase printed, kept as the step's transcript.</param>
/// <param name="Report">What the step reports as it ends, for a step that reports more than being done.</param>
public sealed record ToolStepOutcome<T>(T Value, string Transcript, StepReport? Report = null);
