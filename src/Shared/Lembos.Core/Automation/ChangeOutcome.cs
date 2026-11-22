namespace Lembos.Core.Automation;

/// <summary>
/// How a change that an apply or a destroy made to one resource ended, as the tool reported it per resource (ADR012).
/// </summary>
public enum ChangeOutcome
{
    Done = 1,

    /// <summary>The tool tried it and it failed: the step's error and its log say why.</summary>
    Failed = 2,

    /// <summary>
    /// The tool started it and did not report that it ended, because it was stopped or went away. What exists there is
    /// not known until the next plan reads it.
    /// </summary>
    Unfinished = 3,

    /// <summary>The tool stopped before it reached it, so it was not changed.</summary>
    NotReached = 4
}
