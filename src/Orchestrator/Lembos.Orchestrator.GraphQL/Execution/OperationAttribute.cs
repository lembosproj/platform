using System.Reflection;
using HotChocolate.Types.Descriptors;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>Names the request a root field carries, so it can be found without opening the generic.</summary>
public interface IOperationField
{
    Type RequestType { get; }
}

/// <summary>
/// Binds a root field to the command or query it dispatches, so <c>SchemaSurfaceTests</c> can check that no request
/// is left without a field (ADR009).
/// <para>
/// It also sets the field's policy from the request's own <c>[RequiresPermission]</c>, so a permission is written
/// once, next to its handler.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class OperationAttribute<TRequest> : ObjectFieldDescriptorAttribute, IOperationField
    where TRequest : class
{
    public Type RequestType => typeof(TRequest);

    protected override void OnConfigure(
        IDescriptorContext context,
        IObjectFieldDescriptor descriptor,
        MemberInfo? member)
    {
        var permission = typeof(TRequest).GetCustomAttribute<RequiresPermissionAttribute>()
            ?? throw new InvalidOperationException(
                $"'{typeof(TRequest).Name}' carries no [RequiresPermission]. A request with no permission is "
                + "reachable by any authenticated caller, so it cannot be exposed. PermissionRegistry refuses "
                + "this at startup too — this message names the field that reached it first.");

        descriptor.Authorize(PermissionPolicy.For(permission.Permission));
        descriptor.Tag(ModuleTag.For(typeof(TRequest)));
        PublicSurface.MarkIfInternal(descriptor, permission.Permission);
    }
}

/// <summary>
/// The Module a request belongs to, taken from its namespace. The schema groups by a tag, not by nesting, because
/// GraphQL only guarantees serial execution for top-level mutation fields.
/// </summary>
internal static class ModuleTag
{
    private const string Root = "Lembos.Orchestrator.Application.";

    internal static string For(Type request)
    {
        var ns = request.Namespace ?? string.Empty;

        if (!ns.StartsWith(Root, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"'{request.FullName}' is not in the Application layer, so it has no Module to tag with.");

        var module = ns[Root.Length..].Split('.')[0];
        return module.ToLowerInvariant();
    }
}
