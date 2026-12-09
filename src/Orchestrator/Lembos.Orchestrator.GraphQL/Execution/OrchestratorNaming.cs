using HotChocolate.Types.Descriptors;
using Lembos.Core.Infrastructure;
using Microsoft.Extensions.ObjectPool;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// Renames the Application layer's types for the schema.
/// </summary>
/// <remarks>
/// A convention here, not <c>[GraphQLName]</c> on the records, so the Application layer needs no Hot Chocolate
/// reference.
/// <list type="bullet">
/// <item><c>CreateApiCommand</c> → <c>CreateApiInput</c>: a command is only ever an input object.</item>
/// <item><c>ApiModel</c> → <c>Api</c> and <c>CatalogMetadataDto</c> → <c>CatalogMetadata</c>: the suffixes matter
/// only in C#.</item>
/// <item>A type already named <c>…Input</c>, such as <c>CreateApiInput</c>, keeps its name.</item>
/// </list>
/// Query records get no name, because a query is a field's argument list, not a type.
/// </remarks>
// The XML documentation provider, not the base class's default. The parameterless base constructor reads no
// documentation at all, so a convention of our own would leave every type from the Application, Domain and Core
// assemblies without its description (ADR009).
internal sealed class OrchestratorNaming() : DefaultNamingConventions(
    new XmlDocumentationProvider(new XmlDocumentationFileResolver(), new DefaultObjectPoolProvider().CreateStringBuilderPool()))
{
    /// <summary>
    /// Enums whose own name is already a type in the schema. Each one is named after the field that carries it.
    /// </summary>
    private static readonly Dictionary<Type, string> EnumNames = new()
    {
        [typeof(BlueprintVersionAvailability)] = "AvailabilityStatus"
    };

    public override string GetTypeName(Type type, TypeKind kind)
    {
        if (kind == TypeKind.Enum && EnumNames.TryGetValue(type, out var enumName))
            return enumName;

        var name = base.GetTypeName(type, kind);

        // Longest suffix first. The base convention has already appended "Input" to input object types by
        // the time this runs, so a command arrives as "CreateApiCommandInput" rather than "CreateApiCommand"
        // — matching only the bare suffix silently left every one of the 222 inputs unshortened.
        return name switch
        {
            _ when name.EndsWith("CommandInput", StringComparison.Ordinal) =>
                name[..^"CommandInput".Length] + "Input",
            _ when name.EndsWith("Command", StringComparison.Ordinal) =>
                name[..^"Command".Length] + "Input",
            _ when name.EndsWith("DtoInput", StringComparison.Ordinal) =>
                name[..^"DtoInput".Length] + "Input",
            _ when name.EndsWith("Model", StringComparison.Ordinal) =>
                name[..^"Model".Length],
            _ when name.EndsWith("Dto", StringComparison.Ordinal) =>
                name[..^"Dto".Length],
            _ => name
        };
    }
}
