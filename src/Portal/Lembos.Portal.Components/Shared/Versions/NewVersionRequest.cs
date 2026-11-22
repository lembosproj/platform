namespace Lembos.Portal.Components.Shared.Versions;

/// <summary>A draft as the new-version sheet holds it.</summary>
/// <param name="CopyFrom">The version it starts from. Null starts empty.</param>
/// <param name="TargetId">The target it runs on, for a page that asks for one. Null otherwise.</param>
/// <param name="BuiltFromId">
/// The blueprint version it is built from, for a page that asks for one. Null otherwise.
/// </param>
public sealed record NewVersionRequest(string Tag, Guid? CopyFrom, string? Notes, Guid? TargetId, Guid? BuiltFromId = null);

/// <summary>
/// A choice a version may be started on: a target it runs on, or a blueprint version it is built from.
/// </summary>
public sealed record TargetChoice(Guid Id, string Label);
