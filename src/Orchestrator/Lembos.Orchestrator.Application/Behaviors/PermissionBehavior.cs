using System.Reflection;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// The first authorization layer: may this principal do this <em>class</em> of thing?
/// </summary>
/// <remarks>
/// The required permission is read once per closed generic type into a static, so the reflection cost is paid at the
/// first dispatch and never again. The main reason for DispatchR is that dispatch itself does no reflection, and an
/// attribute lookup per request would lose that.
/// <para>
/// A request with no <see cref="RequiresPermissionAttribute"/> passes this layer, so <c>PermissionRegistry</c> fails
/// startup if any command or query is missing one. For a read, this layer is the whole answer. A principal that holds a
/// <c>:read</c> permission reads every row of that type. Reach limits what they may <em>change</em>, not what they may
/// see (ADR006). The <c>OwnerIds</c> that a list query accepts is a filter the caller asks for, not one enforced on
/// them.
/// </para>
/// <para>
/// A few commands need only a <c>:read</c> permission, because they change nothing but the caller's own settings. An
/// account acting for a person is refused them, or an agent that may only read could redirect that person's
/// notifications (ADR006).
/// </para>
/// </remarks>
public sealed class PermissionBehavior<TRequest, TResponse>(ICurrentPrincipal principal)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    private static readonly Permission? Required = ResolveRequiredPermission();

    private static readonly bool ChangesOwnSettings =
        typeof(ICommand).IsAssignableFrom(typeof(TRequest)) && Required?.Action == "read";

    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        if (Required is not null && !principal.HasPermission(Required))
        {
            throw new ForbiddenException(
                $"Permission '{Required}' is required to perform this operation.");
        }

        if (ChangesOwnSettings && principal.ActorId is { } actorId && actorId != principal.PrincipalId)
        {
            throw new ForbiddenException(
                "Only the person themselves may change this. An account acting for them may not.");
        }

        return NextPipeline.Handle(request, cancellationToken);
    }

    private static Permission? ResolveRequiredPermission()
    {
        var attribute = typeof(TRequest).GetCustomAttribute<RequiresPermissionAttribute>(inherit: false);
        return attribute is null ? null : Permission.Parse(attribute.Permission);
    }
}
