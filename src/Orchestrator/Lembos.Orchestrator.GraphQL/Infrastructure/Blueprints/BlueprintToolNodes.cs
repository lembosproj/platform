using HotChocolate.Types;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

// How a level is built and applied: an interface, and one type per tool with only what that tool says of it. A reader
// asks for each with a fragment, so a chart is never offered the providers of a module as null. Each implementation is
// registered here: an interface knows nothing of the types a reader may meet unless the schema is told.

/// <summary>
/// How a blueprint level is built and applied: its artifact, the tool and its pinned version. Read with a fragment
/// per tool.
/// </summary>
[InterfaceType<BlueprintToolModel>]
public static partial class BlueprintToolNode;

/// <summary>
/// What every module tool holds: its state, the providers its module needs, and its drift rules. One fragment reads
/// it, whichever tool applies the module.
/// </summary>
[InterfaceType<ModuleToolModel>]
public static partial class ModuleToolNode;

[ObjectType<TerraformToolModel>]
public static partial class TerraformToolNode;

[ObjectType<OpenTofuToolModel>]
public static partial class OpenTofuToolNode;

[ObjectType<HelmToolModel>]
public static partial class HelmToolNode;

/// <summary>
/// A draft's drift rules as input, in its tool's words. It is <c>@oneOf</c>, so exactly one list is sent (see ADR009).
/// </summary>
public sealed class DriftIgnoresInputType : InputObjectType<DriftIgnoresInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<DriftIgnoresInput> descriptor) =>
        descriptor.OneOf();
}

// What a module was read to need: an interface per outcome, and one per way a requirement is answered, so a provider
// that needs no target is never offered a target type or key as null.

/// <summary>What a level's module was read to need of providers, or why it could not be read.</summary>
[InterfaceType<ProviderReadingModel>]
public static partial class ProviderReadingNode;

[ObjectType<ProvidersReadModel>]
public static partial class ProvidersReadNode;

[ObjectType<ProvidersUnreadableModel>]
public static partial class ProvidersUnreadableNode;

/// <summary>A provider configuration a level's module needs, and how the platform answers it.</summary>
[InterfaceType<ProviderRequirementModel>]
public static partial class ProviderRequirementNode;

[ObjectType<TargetedProviderRequirementModel>]
public static partial class TargetedProviderRequirementNode;

[ObjectType<CredentiallessProviderRequirementModel>]
public static partial class CredentiallessProviderRequirementNode;

[ObjectType<ModuleConfiguredProviderRequirementModel>]
public static partial class ModuleConfiguredProviderRequirementNode;

[ObjectType<UnsupportedProviderRequirementModel>]
public static partial class UnsupportedProviderRequirementNode;

// Where a Terraform level keeps its state: an interface, and one type per backend with only that backend's settings.

/// <summary>Where a Terraform level keeps its state: with the platform, or in a backend under a key.</summary>
[InterfaceType<TerraformStateModel>]
public static partial class TerraformStateNode;

[ObjectType<PlatformStateModel>]
public static partial class PlatformStateNode;

[ObjectType<S3StateModel>]
public static partial class S3StateNode;

[ObjectType<KubernetesStateModel>]
public static partial class KubernetesStateNode;

[ObjectType<AzureRmStateModel>]
public static partial class AzureRmStateNode;

[ObjectType<GcsStateModel>]
public static partial class GcsStateNode;

/// <summary>How S3 state is locked.</summary>
[InterfaceType<S3StateLockModel>]
public static partial class S3StateLockNode;

[ObjectType<DynamoTableLockModel>]
public static partial class DynamoTableLockNode;

[ObjectType<LockfileLockModel>]
public static partial class LockfileLockNode;
