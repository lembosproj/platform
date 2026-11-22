using System.Reflection;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A generated read type, answering only what a test names.
/// </summary>
/// <remarks>
/// The client's read types are interfaces several levels deep — an environment has instances, each with an
/// observation and a bound target — and a test about one of those facts should not have to construct every
/// other. <c>Stub.Of&lt;IX&gt;(new { Name = "prod" })</c> answers <c>Name</c> from the anonymous object and
/// everything else with its default: an empty list for a list, null for a reference, zero for a value.
/// <para>
/// Interfaces only, because that is what the generator exposes and what the code under test reads.
/// </para>
/// </remarks>
public class Stub : DispatchProxy
{
    private IReadOnlyDictionary<string, object?> _values = new Dictionary<string, object?>();

    public static T Of<T>(object? values = null) where T : class
    {
        var stub = Create<T, Stub>();
        ((Stub)(object)stub)._values = values?.GetType().GetProperties()
            .ToDictionary(property => property.Name, property => property.GetValue(values))
            ?? new Dictionary<string, object?>();
        return stub;
    }

    /// <summary>
    /// A stub of the type <typeparamref name="TOwner"/>'s <paramref name="property"/> is declared as.
    /// </summary>
    /// <remarks>
    /// For a selection nested in a fragment several operations spread: the generator names its type after whichever
    /// operation it reads first, and that order differs between machines, so a test cannot name it.
    /// </remarks>
    public static object For<TOwner>(string property, object values) => OfType(DeclaredType<TOwner>(property), values);

    /// <summary>
    /// A stub of the type an item of <typeparamref name="TOwner"/>'s <paramref name="list"/> declares its
    /// <paramref name="property"/> as — for a selection nested in a list's items, named for the reason
    /// <see cref="For{TOwner}"/> is.
    /// </summary>
    public static object ForItemOf<TOwner>(string list, string property, object values) =>
        OfType(
            DeclaredType<TOwner>(list).GetGenericArguments()[0].GetProperty(property)?.PropertyType
            ?? throw new ArgumentException($"An item of {typeof(TOwner).Name}.{list} has no property '{property}'.", nameof(property)),
            values);

    /// <summary>
    /// A stub of the type <typeparamref name="TOwner"/>'s <paramref name="property"/> declares its <paramref name="nested"/>
    /// as — for a selection nested in a nested object, named for the reason <see cref="For{TOwner}"/> is.
    /// </summary>
    public static object ForNested<TOwner>(string property, string nested, object values) =>
        OfType(
            DeclaredType<TOwner>(property).GetProperty(nested)?.PropertyType
            ?? throw new ArgumentException($"{typeof(TOwner).Name}.{property} has no property '{nested}'.", nameof(nested)),
            values);

    /// <summary>A list of stubs of the element type <typeparamref name="TOwner"/>'s <paramref name="property"/> holds.</summary>
    /// <remarks>
    /// Named by the property for the reason <see cref="For{TOwner}"/> is. An item given as <see cref="Shaped"/> is a
    /// stub of the one generated type that is both the element type and its shape: for a list of an interface whose
    /// items are of several types.
    /// </remarks>
    public static Array ListFor<TOwner>(string property, params object[] items)
    {
        var element = DeclaredType<TOwner>(property).GetGenericArguments()[0];
        var list = Array.CreateInstance(element, items.Length);

        for (var index = 0; index < items.Length; index++)
            list.SetValue(
                items[index] is Shaped shaped
                    ? OfType(ShapedType(element, shaped.Shape), shaped.Values)
                    : OfType(element, items[index]),
                index);

        return list;
    }

    /// <summary>
    /// An item of <see cref="ListFor{TOwner}"/> that is of the element type and of <paramref name="Shape"/>.
    /// </summary>
    public sealed record Shaped(Type Shape, object Values);

    /// <summary>
    /// A stub of the one generated type that is both what <typeparamref name="TOwner"/>'s <paramref name="property"/> is
    /// declared as and <typeparamref name="TShape"/> — for a selection of an interface, read through the fragment of
    /// the type it turns out to be.
    /// </summary>
    /// <remarks>Found rather than named, for the reason <see cref="For{TOwner}"/> is.</remarks>
    public static object ForShape<TOwner, TShape>(string property, object values)
    {
        return OfType(ShapedType(DeclaredType<TOwner>(property), typeof(TShape)), values);
    }

    private static Type ShapedType(Type declared, Type shape) =>
        declared.Assembly.GetTypes().Single(candidate =>
            candidate.IsInterface && candidate != declared
            && declared.IsAssignableFrom(candidate) && shape.IsAssignableFrom(candidate));

    private static Type DeclaredType<TOwner>(string property) =>
        typeof(TOwner).GetProperty(property)?.PropertyType
        ?? throw new ArgumentException($"{typeof(TOwner).Name} has no property '{property}'.", nameof(property));

    private static object OfType(Type type, object values) =>
        typeof(Stub).GetMethod(nameof(Of))!.MakeGenericMethod(type).Invoke(null, [values])!;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        if (!targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
            throw new NotSupportedException($"{targetMethod.Name} is not a property.");

        var name = targetMethod.Name["get_".Length..];
        var type = targetMethod.ReturnType;

        if (_values.TryGetValue(name, out var value))
            return value;

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            return Array.CreateInstance(type.GetGenericArguments()[0], 0);

        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}
