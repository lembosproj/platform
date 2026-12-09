using System.Text.RegularExpressions;
using HotChocolate.Configuration;
using HotChocolate.Types.Descriptors.Configurations;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// The schema's descriptions are the code's doc comments (ADR009). This takes out what only a reader of this
/// repository can follow, so a client reads the contract on its own.
/// </summary>
/// <remarks>
/// A comment cites the decision behind it as "(ADR013)", which the code conventions ask for and a client cannot open.
/// The citation stays in the code and leaves the schema.
/// </remarks>
internal static partial class SchemaDescriptions
{
    [GeneratedRegex(@"\s*\((?:see )?ADR\d{3}(?:[,;]\s*(?:see )?ADR\d{3})*\)")]
    private static partial Regex Citation();

    internal static string? ForClients(string? description) =>
        description is null ? null : Citation().Replace(description, string.Empty);

    internal sealed class Interceptor : TypeInterceptor
    {
        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            configuration.Description = ForClients(configuration.Description);

            switch (configuration)
            {
                case ObjectTypeConfiguration type:
                    foreach (var field in type.Fields)
                        Clean(field, field.Arguments);
                    break;
                case InterfaceTypeConfiguration type:
                    foreach (var field in type.Fields)
                        Clean(field, field.Arguments);
                    break;
                case InputObjectTypeConfiguration type:
                    foreach (var field in type.Fields)
                        field.Description = ForClients(field.Description);
                    break;
                case EnumTypeConfiguration type:
                    foreach (var value in type.Values)
                        value.Description = ForClients(value.Description);
                    break;
            }
        }

        private static void Clean(FieldConfiguration field, IEnumerable<ArgumentConfiguration> arguments)
        {
            field.Description = ForClients(field.Description);
            foreach (var argument in arguments)
                argument.Description = ForClients(argument.Description);
        }
    }
}
