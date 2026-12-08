using System.Reflection;
using HotChocolate.Types.Descriptors;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// Tags a public field <c>portal</c>: shaped for one of the Portal's screens, outside the API's compatibility promise,
/// and left out of the published contract (ADR009).
/// </summary>
/// <remarks>
/// It stays on the public schema rather than the internal one, because the Portal reads it as the signed-in person
/// and the internal schema serves only the platform's own machines.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PortalOnlyAttribute : ObjectFieldDescriptorAttribute
{
    public const string Tag = "portal";

    protected override void OnConfigure(IDescriptorContext context, IObjectFieldDescriptor descriptor, MemberInfo? member)
    {
        descriptor.Tag(Tag);
        PublicSurface.MarkPortal(descriptor);
    }
}
