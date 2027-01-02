namespace Lembos.Core.Automation;

/// <summary>
/// What happened outside Lembos to one thing a tool left in place: a Terraform resource, or an object that a chart's
/// release installed (ADR005).
/// </summary>
public enum DriftChange
{
    /// <summary>It exists, but its attributes or fields differ from what the tool left.</summary>
    Changed = 1,

    /// <summary>It no longer exists.</summary>
    Gone = 2,

    /// <summary>
    /// It exists and is marked as the release's own, but the release does not install it. It was left behind, or made
    /// by hand with those marks. Only a chart's check finds one, because a module's state knows only what it made.
    /// </summary>
    Extra = 3,

    /// <summary>
    /// The latest deployment left it in place, but the tool's state no longer records it. The tool would make it again,
    /// so it is adopted instead where it still stands. Only a module's check finds one.
    /// </summary>
    OutsideState = 4
}
