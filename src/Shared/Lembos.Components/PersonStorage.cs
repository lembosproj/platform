namespace Lembos.Components;

/// <summary>What a page keeps in the browser for the signed-in person, which signing out forgets.</summary>
public static class PersonStorage
{
    /// <summary>
    /// The start of every such key. Lembos.Components.SignOut.js removes each key that starts with it when the person
    /// signs out, so the next person on a shared machine finds none of it.
    /// </summary>
    public const string Prefix = "lembos.person.";

    /// <summary>A key for <paramref name="name"/>, kept apart per person, so two people on one browser do not share it.</summary>
    public static string Key(string name, string? subject) => $"{Prefix}{name}.{subject ?? "anyone"}";
}
