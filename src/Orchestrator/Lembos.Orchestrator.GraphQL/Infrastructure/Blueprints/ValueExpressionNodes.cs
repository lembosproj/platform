using HotChocolate.Types;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

// How a value is said, and what a reference reads: an interface each, and one type per case with only the fields that
// case has (ADR003). A reader asks for each with a fragment, so a field one case lacks is never offered as null on
// another. Each implementation is registered here: an interface knows nothing of the types a reader may meet unless the
// schema is told.

/// <summary>How one value is written. Read with a fragment per case.</summary>
[InterfaceType<ValueExpressionModel>]
public static partial class ValueExpressionNode;

[ObjectType<LiteralExpressionModel>]
public static partial class LiteralExpressionNode;

[ObjectType<ReferenceExpressionModel>]
public static partial class ReferenceExpressionNode;

[ObjectType<TemplateExpressionModel>]
public static partial class TemplateExpressionNode;

[ObjectType<DerivationExpressionModel>]
public static partial class DerivationExpressionNode;

[ObjectType<SecretExpressionModel>]
public static partial class SecretExpressionNode;

/// <summary>A read from one scope. Read with a fragment per scope.</summary>
[InterfaceType<ValueReferenceModel>]
public static partial class ValueReferenceNode;

[ObjectType<DependencyReferenceModel>]
public static partial class DependencyReferenceNode;

[ObjectType<ArtifactReferenceModel>]
public static partial class ArtifactReferenceNode;

[ObjectType<ContextReferenceModel>]
public static partial class ContextReferenceNode;

[ObjectType<EnvironmentOutputReferenceModel>]
public static partial class EnvironmentOutputReferenceNode;

[ObjectType<LevelOutputReferenceModel>]
public static partial class LevelOutputReferenceNode;

[ObjectType<ResolvedInputReferenceModel>]
public static partial class ResolvedInputReferenceNode;

/// <summary>An expression as input. It is <c>@oneOf</c>, so exactly one member is set (see ADR009).</summary>
public sealed class ValueExpressionInputType : InputObjectType<ValueExpressionInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<ValueExpressionInput> descriptor) =>
        descriptor.OneOf();
}

/// <summary>A reference as input. It is <c>@oneOf</c>, with one member per scope it may read.</summary>
public sealed class ValueReferenceInputType : InputObjectType<ValueReferenceInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<ValueReferenceInput> descriptor) =>
        descriptor.OneOf();
}
