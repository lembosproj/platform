namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// One person as the external directory describes them.
/// </summary>
/// <param name="ExternalId">
/// The directory's own stable id, such as a GitHub numeric id or an Entra object id. Not the email, because
/// addresses are changed and reassigned.
/// </param>
/// <param name="DisplayName">A real name where the directory has one, and the handle otherwise. Never blank.</param>
/// <param name="Roles">The built-in roles the directory confers on them, by name.</param>
/// <remarks>
/// Where role bindings are configured, the roles are the whole answer: the Orchestrator removes any other role the
/// person holds, apart from the default role. Without bindings, an empty set changes nothing.
/// </remarks>
public sealed record DirectoryMember(
    string ExternalId,
    string Email,
    string DisplayName,
    string? AvatarUrl = null,
    string? ProfileUrl = null,
    IReadOnlyList<string>? Roles = null)
{
    /// <summary>The conferred roles, never null — an unbound directory confers none.</summary>
    public IReadOnlyList<string> ConferredRoles => Roles ?? [];
}

/// <summary>Where the platform learns who works here (ADR010).</summary>
public interface IDirectorySource
{
    /// <summary>
    /// The directory's name, as messages show it. It is also the key of the directory's own fields in
    /// <c>DirectoryAttributesConfig.Defaults</c>.
    /// </summary>
    string Name { get; }

    /// <summary>Everyone the directory currently considers a member: the whole set, never a delta (ADR010).</summary>
    Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default);
}
