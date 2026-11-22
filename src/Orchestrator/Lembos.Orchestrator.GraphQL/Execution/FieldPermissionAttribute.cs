using System.Reflection;
using HotChocolate.Types.Descriptors;
using Lembos.Core.Authorization;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>The permission a nested field requires.</summary>
/// <remarks>
/// Root fields take theirs from the request (<see cref="OperationAttribute{TRequest}"/>). A nested field is resolved
/// by a DataLoader over a read store, so no pipeline behavior gates it (ADR009). A misspelled permission yields no
/// policy, so the field fails to build.
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FieldPermissionAttribute(string permission) : ObjectFieldDescriptorAttribute
{
    public string Permission { get; } = permission;

    protected override void OnConfigure(
        IDescriptorContext context,
        IObjectFieldDescriptor descriptor,
        MemberInfo? member)
    {
        descriptor.Authorize(PermissionPolicy.For(Permission));
        PublicSurface.MarkIfInternal(descriptor, Permission);
    }
}
