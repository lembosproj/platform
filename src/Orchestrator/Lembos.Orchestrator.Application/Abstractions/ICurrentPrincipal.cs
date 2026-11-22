using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// The principal behind the current request. The transport resolves it from the validated token.
/// </summary>
/// <remarks>
/// Permissions are carried here, not looked up per handler. They are needed on nearly every command, and they come from
/// the claims that the Identity Server issued. Working them out again during the request would let a handler disagree
/// with the pipeline that already checked it.
/// <para>
/// Ownership reach is <em>not</em> here, and that is the difference between the two layers. A permission is something
/// Identity asserts. Group membership is the Orchestrator's own data. So reach is resolved from its tables through
/// <see cref="ICurrentPrincipalReach"/>, not read from a token that cannot know it.
/// </para>
/// </remarks>
public interface ICurrentPrincipal
{
    /// <summary>
    /// The acting principal — a person or a machine — or null when the request is unauthenticated.
    /// </summary>
    Guid? PrincipalId { get; }

    /// <summary>The RBAC permissions of all the principal's roles, combined into one flat set.</summary>
    IReadOnlyCollection<Permission> Permissions { get; }

    /// <summary>
    /// The service account acting on the principal's behalf, or null when they are acting directly.
    /// </summary>
    /// <remarks>
    /// It is set from the token's <c>act</c> claim. The permissions already reflect the delegation, because Identity
    /// intersects them before it issues the token. But reach is this service's own data, so the reach half of the
    /// intersection is resolved from this id (<c>CurrentPrincipalReach</c>, ADR006).
    /// </remarks>
    Guid? ActorId { get; }
}

public static class CurrentPrincipalExtensions
{
    /// <summary>The acting principal's id. Throws <see cref="UnauthenticatedException"/> when there is none.</summary>
    public static Guid RequirePrincipalId(this ICurrentPrincipal principal) =>
        principal.PrincipalId ?? throw new UnauthenticatedException();

    /// <remarks>
    /// No system bypass. Every principal's permissions come from its roles, including the platform's own, so
    /// there is exactly one answer to "what may this actor do" and an audit of that answer is complete.
    /// </remarks>
    public static bool HasPermission(this ICurrentPrincipal principal, Permission permission) =>
        principal.Permissions.Contains(permission);
}
