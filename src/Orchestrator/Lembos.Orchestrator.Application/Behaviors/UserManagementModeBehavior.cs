using System.Reflection;
using DispatchR.Abstractions.Send;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// Refuses commands whose subject an external directory owns.
/// </summary>
/// <remarks>
/// It is not an authorization layer. It answers a question that the three layers cannot. Permission asks whether the
/// caller may do this class of thing. Ownership asks whether they reach this entity. Policy asks whether the facts
/// permit it. All three can say yes while the answer is still no, because in directory-sourced mode this service may
/// not write the field at all. An administrator is refused here exactly as anyone else is.
/// <para>
/// It comes after the permission layer deliberately. A caller without the permission should be told that they lack the
/// permission. Being told "the directory owns this" would reveal the platform's configuration to someone who may not
/// act on it anyway.
/// </para>
/// <para>
/// The mode is read once per closed generic into a static, as <see cref="PermissionBehavior{TRequest,TResponse}"/>
/// does. The main reason for DispatchR is that dispatch does no reflection, and an attribute lookup per request would
/// lose that.
/// </para>
/// </remarks>
public sealed class UserManagementModeBehavior<TRequest, TResponse>(UserManagementConfig options)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    private static readonly DirectoryOwnedAttribute? Owned =
        typeof(TRequest).GetCustomAttribute<DirectoryOwnedAttribute>(inherit: false);

    private static readonly string? OwnedField = Owned?.Field;

    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        // The second condition is only asked of the commands that opt into it. A field the directory owns by
        // definition — who exists, what they are called — is refused whenever the mode says so; roles are
        // refused only once something is actually bound to confer them.
        var owned = OwnedField is not null
            && options.IsDirectorySourced
            && (!Owned!.OnlyWhenRolesAreBound || options.DirectoryOwnsRoles);

        if (owned)
        {
            throw new ForbiddenException(
                $"{OwnedField} is managed by the external directory this platform is configured against, "
                + "so it cannot be changed here. Change it in the directory; the next sync will bring it "
                + "across.");
        }

        return NextPipeline.Handle(request, cancellationToken);
    }
}
