namespace Lembos.Core.Automation;

/// <summary>
/// What a plan or a diff would do to one thing: a Terraform resource, or a Kubernetes object a chart renders (ADR012).
/// </summary>
/// <remarks>
/// Only actions that change something are listed. A Terraform read, no-op or forget changes nothing, and Terraform's
/// own summary leaves them out too.
/// </remarks>
public enum ChangeAction
{
    Create = 1,

    /// <summary>Changed in place.</summary>
    Update = 2,

    Delete = 3,

    /// <summary>Destroyed and made again, in either order: it counts as one added and one destroyed.</summary>
    Replace = 4,

    /// <summary>
    /// Brought under the tool's state where it already stands, as a person asked when the tool found it there outside
    /// the state (ADR012). Terraform makes nothing and changes nothing to import it.
    /// </summary>
    Import = 5
}

/// <summary>How many changes a plan or a diff lists at most; the rest are counted, not named.</summary>
public static class PlannedChangeList
{
    /// <summary>A plan larger than this is read in its transcript.</summary>
    public const int MaxListed = 200;

    /// <summary>
    /// How much of the error a tool gave for one change is kept with it; the log has the whole of it.
    /// </summary>
    public const int MaxError = 2_000;

    /// <summary>How many changed attributes a drift check names for one resource; the log has the rest.</summary>
    public const int MaxAttributes = 100;

    /// <summary>
    /// How long what one resource holds may be, as JSON: a side of a drifted resource, or a resource as a deployment
    /// left it. A resource whose values are longer keeps its name only, and the log has the values.
    /// </summary>
    public const int MaxValues = 8_192;

    /// <summary>
    /// How long all of one report's values may be together: a drift check's, or what a deployment left in place. The
    /// resources after that keep their names only, so one large module cannot fill the record of its step.
    /// </summary>
    public const int MaxValuesInAll = 262_144;
}
