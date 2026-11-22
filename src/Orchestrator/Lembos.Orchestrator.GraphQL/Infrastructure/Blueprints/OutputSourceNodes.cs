using HotChocolate.Types;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

// Where an output's value comes from: an interface, and one type per source with only the fields that source has
// (ADR003). Each implementation is registered here, as an interface knows nothing of the types a reader may meet.

/// <summary>Where an output's value comes from. Read with a fragment per source.</summary>
[InterfaceType<OutputSourceModel>]
public static partial class OutputSourceNode;

[ObjectType<OwnOutputModel>]
public static partial class OwnOutputNode;

[ObjectType<DeclaredOutputModel>]
public static partial class DeclaredOutputNode;

[ObjectType<ReferenceOutputModel>]
public static partial class ReferenceOutputNode;

[ObjectType<TemplateOutputModel>]
public static partial class TemplateOutputNode;

[ObjectType<SecretOutputModel>]
public static partial class SecretOutputNode;

[ObjectType<ExtractOutputModel>]
public static partial class ExtractOutputNode;

/// <summary>An output's source as input. It is <c>@oneOf</c>, so exactly one member is set (see ADR009).</summary>
public sealed class OutputSourceInputType : InputObjectType<OutputSourceInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<OutputSourceInput> descriptor) =>
        descriptor.OneOf();
}
