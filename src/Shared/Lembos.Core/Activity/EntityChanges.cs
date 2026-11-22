namespace Lembos.Core.Activity;

/// <summary>
/// What an announcement says happened to an entity: enough for a page to decide whether it is affected,
/// and no more.
/// </summary>
/// <remarks>
/// Strings rather than an enum, because statuses cross the schema as strings (ADR009) and the Portal parses the
/// subscription document by hand. Every change except <see cref="Changed"/> can move a row into or out of a list of
/// active rows, so it reaches lists that do not follow that row (ADR013).
/// </remarks>
public static class EntityChanges
{
    public const string Created = "created";
    public const string Changed = "changed";
    public const string Archived = "archived";
    public const string Restored = "restored";
    public const string Deleted = "deleted";

    /// <summary>Whether a change makes an entity appear in, or leave, the active population of its type.</summary>
    public static bool AltersPopulation(string change) =>
        !string.Equals(change, Changed, StringComparison.Ordinal);
}
