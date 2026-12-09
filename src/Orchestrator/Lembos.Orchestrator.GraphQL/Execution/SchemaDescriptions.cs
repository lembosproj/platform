using System.Reflection;
using System.Text.RegularExpressions;
using HotChocolate.Configuration;
using HotChocolate.Types.Descriptors.Configurations;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// The schema's descriptions are the code's doc comments (ADR009). This takes out what only a reader of this
/// repository can follow, so a client reads the contract on its own.
/// </summary>
/// <remarks>
/// A comment cites the decision behind it as "(ADR013)", which the code conventions ask for and a client cannot open.
/// The citation stays in the code and leaves the schema.
/// <para>
/// It also says which values a closed-set string takes, from the <see cref="AcceptedValuesAttribute"/> where it is
/// declared. Those sets cross the wire as strings (see ADR008), so without this the schema said "String" and a client
/// learned the values from a refusal.
/// </para>
/// </remarks>
internal static partial class SchemaDescriptions
{
    [GeneratedRegex(@"\s*\((?:see )?ADR\d{3}(?:[,;]\s*(?:see )?ADR\d{3})*\)")]
    private static partial Regex Citation();

    internal static string? ForClients(string? description) =>
        description is null ? null : Citation().Replace(description, string.Empty);

    /// <summary>The description, followed by the values the field takes when it is a closed set.</summary>
    internal static string? WithAcceptedValues(string? description, ICustomAttributeProvider? declared, Type? declaredType)
    {
        if (declared?.GetCustomAttributes(typeof(AcceptedValuesAttribute), inherit: false).FirstOrDefault()
            is not AcceptedValuesAttribute accepted)
            return description;

        var many = declaredType is not null && declaredType != typeof(string)
                   && typeof(System.Collections.IEnumerable).IsAssignableFrom(declaredType);
        var values = $"{(many ? "Each one of" : "One of")}: {string.Join(", ", accepted.Values)}.";
        return string.IsNullOrWhiteSpace(description) ? values : $"{description.TrimEnd()} {values}";
    }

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
                        field.Description = WithAcceptedValues(
                            ForClients(field.Description), field.Property, field.Property?.PropertyType);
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

            // The source generator builds a field without the reflection a runtime-built one keeps on each argument,
            // so the parameter is found on the resolver by name when the argument does not carry it.
            var resolver = field is ObjectFieldConfiguration objectField
                ? (objectField.ResolverMember ?? objectField.Member) as MethodInfo
                : null;
            foreach (var argument in arguments)
            {
                var parameter = argument.Parameter
                                ?? resolver?.GetParameters().FirstOrDefault(candidate => candidate.Name == argument.Name);
                argument.Description = WithAcceptedValues(
                    ForClients(argument.Description), parameter, parameter?.ParameterType);
            }
        }
    }
}
