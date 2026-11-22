namespace Lembos.Portal.Components.Shared.Values;

/// <summary>What an item of a merged list does to the list above it.</summary>
public static class ListMarks
{
    /// <summary>It matches an item in the list above, and is merged into it.</summary>
    public const string Merge = "merge";

    /// <summary>It matches no item in the list above, and is added at the end.</summary>
    public const string Append = "append";

    /// <summary>An item of the list above, shown here unchanged. This layer writes nothing about it.</summary>
    public const string Inherited = "inherited";
}
