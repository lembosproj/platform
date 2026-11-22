namespace Lembos.Core.Automation;

/// <summary>
/// Which type of step group a group is: what it works on, and so what it holds beside its steps (ADR012).
/// </summary>
public enum StepGroupType
{
    /// <summary>Decides whether the work goes on at all, before any instance is touched.</summary>
    Gate = 1,

    /// <summary>
    /// One destination of a release's path, entered or left: what has to be true before anything is deployed or taken
    /// away there.
    /// </summary>
    Destination = 2,

    /// <summary>Builds a blueprint version at one instance: a resource's, a foundation or a slot.</summary>
    Provision = 3,

    /// <summary>
    /// Deploys what a release ships at one instance: a component's build, or an earlier one it returns to.
    /// </summary>
    Release = 4,

    /// <summary>Destroys what exists at one instance with its tool, and ends the instance.</summary>
    Teardown = 5,

    /// <summary>Waits for one slot to empty, and holds it so that nothing else runs there meanwhile.</summary>
    Drain = 6,

    /// <summary>Asks what changed outside Lembos at one instance, and changes nothing.</summary>
    DriftCheck = 7,

    /// <summary>Plans what a draft version would change at one built instance, and changes nothing.</summary>
    Preview = 8,

    /// <summary>One thing a connection check asks.</summary>
    Check = 9,

    /// <summary>A reading of one level's source.</summary>
    Inspect = 10
}
