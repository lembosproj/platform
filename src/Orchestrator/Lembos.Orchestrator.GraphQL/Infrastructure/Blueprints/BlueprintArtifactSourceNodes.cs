using Lembos.Orchestrator.Application.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

// Where a blueprint version's artifact lives: an interface with a type per type of source, each with only its own
// fields, read with a fragment; written as @oneOf, one member per type (ADR009).

/// <summary>Where a blueprint version's artifact lives. Read with a fragment per type of source.</summary>
[InterfaceType<BlueprintArtifactSourceModel>]
public static partial class BlueprintArtifactSourceNode;

/// <summary>A git repository, at a branch, a tag or a commit.</summary>
[ObjectType<GitSourceModel>]
public static partial class GitSourceNode;

/// <summary>An artifact in an OCI registry, at a tag.</summary>
[ObjectType<OciSourceModel>]
public static partial class OciSourceNode;

/// <summary>A source as input. It is <c>@oneOf</c>, with one member per type (see ADR009).</summary>
public sealed class BlueprintArtifactSourceInputType : InputObjectType<BlueprintArtifactSourceInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<BlueprintArtifactSourceInput> descriptor) =>
        descriptor.OneOf();
}
