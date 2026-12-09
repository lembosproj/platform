using System.Reflection;
using Lembos.Orchestrator.Application.Mapping;

namespace Lembos.Orchestrator.Application.Common;

/// <summary>
/// Marks a string the request parses into a closed set, so the published schema can say which values it takes.
/// </summary>
/// <remarks>
/// Closed sets cross the wire as strings and are parsed in <see cref="RequestMapping"/> (see ADR008). Without this, a
/// client learned the values only from a refusal. It goes where the value is declared: a command's property, or a
/// query's argument. <c>SchemaSurfaceTests</c> finds every parse and fails when its field does not carry one.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class AcceptedValuesAttribute : Attribute
{
    /// <param name="type">
    /// An enum, whose every value is accepted, or a value object with a static <c>GetAll()</c> whose items have a
    /// <c>Value</c>, such as a lifecycle stage.
    /// </param>
    public AcceptedValuesAttribute(Type type) => Type = type;

    /// <summary>For a subset of an enum, such as the channels the platform posts to itself, named as the API names them.</summary>
    public AcceptedValuesAttribute(params string[] values) => Listed = values;

    /// <summary>
    /// For the values of a member of <paramref name="type"/>: a property that carries this attribute itself, such as a
    /// filter's, which is how a query's argument in the GraphQL layer names a set without naming the Domain type it is;
    /// or a static list of strings, such as the target providers.
    /// </summary>
    public AcceptedValuesAttribute(Type type, string member)
    {
        Type = type;
        Member = member;
    }

    public string? Member { get; }

    public Type? Type { get; }

    public IReadOnlyList<string>? Listed { get; }

    /// <summary>The values as a client sends them, and as the API returns them where it returns the same set.</summary>
    public IReadOnlyList<string> Values =>
        Listed ?? (Type is null ? [] : Member is null ? Of(Type) : FromList(Type, Member));

    private static IReadOnlyList<string> FromList(Type type, string member)
    {
        var property = type.GetProperty(member, BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                       ?? throw new InvalidOperationException($"{type.Name} has no {member}.");

        if (property.GetCustomAttribute<AcceptedValuesAttribute>() is { } declared)
            return declared.Values;

        return [.. (IEnumerable<string>)(property.GetValue(null)
                                         ?? throw new InvalidOperationException($"{type.Name}.{member} is not a static list."))];
    }

    private static IReadOnlyList<string> Of(Type type)
    {
        if (type.IsEnum)
            return [.. Enum.GetNames(type).Select(RequestMapping.WireName)];

        var all = type.GetMethod("GetAll", BindingFlags.Public | BindingFlags.Static)
                  ?? throw new InvalidOperationException($"{type.Name} is neither an enum nor has a static GetAll().");
        var value = all.ReturnType.GetGenericArguments().Single().GetProperty("Value")
                    ?? throw new InvalidOperationException($"{type.Name}'s values have no Value to name them by.");

        return [.. ((System.Collections.IEnumerable)all.Invoke(null, null)!).Cast<object>().Select(item => (string)value.GetValue(item)!)];
    }
}
