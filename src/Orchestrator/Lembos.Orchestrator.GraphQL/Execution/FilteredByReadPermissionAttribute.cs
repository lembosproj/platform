using System.Reflection;
using HotChocolate.Types.Descriptors;
using Lembos.Core.Authorization;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// A field whose permission is decided per event, not once. Each announcement it yields is withheld unless the
/// subscriber may read the type it names.
/// </summary>
/// <remarks>
/// Only for the entity-activity subscription, whose subscribe method does the filtering (ADR013). This attribute only
/// requires an authenticated caller, which puts the <c>@authorize</c> directive on the field that
/// <c>SchemaSurfaceTests</c> demands of every root field. A field with this attribute and no filtering subscribe
/// method would send every announcement to everyone.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class FilteredByReadPermissionAttribute : ObjectFieldDescriptorAttribute
{
    protected override void OnConfigure(
        IDescriptorContext context,
        IObjectFieldDescriptor descriptor,
        MemberInfo? member) =>
        descriptor.Authorize();
}
