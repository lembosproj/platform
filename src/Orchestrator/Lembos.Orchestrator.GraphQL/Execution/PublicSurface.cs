using HotChocolate.Configuration;
using HotChocolate.Language;
using HotChocolate.Types.Descriptors.Configurations;
using Lembos.Core.Authorization;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// The schema everybody may build against, and the one only the platform's own machines are served (ADR009).
/// </summary>
/// <remarks>
/// Both are built from this one assembly. The public one leaves out every field whose permission is internal, and every
/// subscription. The permission decides, so there is no second list of what is internal.
/// </remarks>
public static class PublicSurface
{
    /// <summary>The schema the platform's machines are served, by name.</summary>
    public const string InternalSchema = "internal";

    /// <summary>
    /// The public schema without the fields shaped for the Portal: what <c>contracts/</c> publishes, and never served.
    /// </summary>
    public const string ContractSchema = "contract";

    public const string PublicPath = "/graphql";

    public const string InternalPath = "/internal/graphql";

    /// <summary>Marks a field the public schema leaves out, when its permission is internal.</summary>
    internal static void MarkIfInternal(IObjectFieldDescriptor descriptor, string permission)
    {
        if (Permission.IsInternalValue(permission))
            descriptor.Extend().Configuration.Features.Set(InternalField.Instance);
    }

    private sealed class InternalField
    {
        public static readonly InternalField Instance = new();
    }

    /// <summary>Marks a field shaped for one of the Portal's screens, which the published contract leaves out.</summary>
    internal static void MarkPortal(IObjectFieldDescriptor descriptor) =>
        descriptor.Extend().Configuration.Features.Set(PortalField.Instance);

    private sealed class PortalField
    {
        public static readonly PortalField Instance = new();
    }

    /// <summary>Leaves the Portal's fields out of the contract schema, as <see cref="Interceptor"/> leaves the internal ones.</summary>
    internal sealed class ContractInterceptor : TypeInterceptor
    {
        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is not ObjectTypeConfiguration type)
                return;

            foreach (var field in type.Fields)
            {
                if (field.GetFeatures().Get<PortalField>() is not null)
                    field.Ignore = true;
            }
        }
    }

    /// <summary>Leaves the internal fields, and the subscriptions, out of the schema it is added to.</summary>
    /// <remarks>
    /// Ignored, not removed, so Hot Chocolate drops the field before its type is completed. Then
    /// <c>RemoveUnreachableTypes</c> also drops a type that only an internal field used.
    /// </remarks>
    internal sealed class Interceptor : TypeInterceptor
    {
        public override void OnAfterResolveRootType(
            ITypeCompletionContext completionContext,
            ObjectTypeConfiguration configuration,
            OperationType operationType)
        {
            // Every subscription is a stream held open on a pod, which is the Portal's to hold for its pages and
            // never a client's: what the community is pushed is the webhook catalog (ADR020).
            if (operationType is OperationType.Subscription)
            {
                foreach (var field in configuration.Fields)
                    field.Ignore = true;
            }
        }

        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is not ObjectTypeConfiguration type)
                return;

            foreach (var field in type.Fields)
            {
                if (field.GetFeatures().Get<InternalField>() is not null)
                    field.Ignore = true;
            }
        }
    }
}
