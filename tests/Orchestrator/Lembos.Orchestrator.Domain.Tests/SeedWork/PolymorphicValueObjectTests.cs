using System.Reflection;
using System.Runtime.CompilerServices;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

/// <summary>
/// What every value with one shape per type must be, found rather than listed — so a union added later is held to it
/// without anyone remembering to add it here (ADR003).
/// </summary>
[TestClass]
public class PolymorphicValueObjectTests
{
    private static readonly Assembly DomainAssembly = typeof(PolymorphicValueObject<>).Assembly;

    /// <summary>The abstract records deriving the base directly: one per union.</summary>
    private static IReadOnlyList<Type> Roots { get; } =
    [
        .. DomainAssembly.GetTypes()
            .Where(type => type is { IsAbstract: true, BaseType: { IsGenericType: true } baseType }
                           && baseType.GetGenericTypeDefinition() == typeof(PolymorphicValueObject<>))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
    ];

    private static IEnumerable<Type> VariantsOf(Type root) =>
        DomainAssembly.GetTypes().Where(type => !type.IsAbstract && root.IsAssignableFrom(type));

    /// <summary>A variant's <c>Type</c>, read as the store reads it: off an instance no constructor ran for.</summary>
    private static object TypeOf(Type variant) =>
        variant.GetProperty(nameof(PolymorphicValueObject<DayOfWeek>.Type))!.GetValue(RuntimeHelpers.GetUninitializedObject(variant))!;

    [TestMethod]
    public void TheUnions_AreFound()
    {
        Assert.Contains(typeof(BlueprintTool), Roots);
        Assert.Contains(typeof(ValueReference), Roots);
        Assert.Contains(typeof(ValueExpression), Roots);
        Assert.Contains(typeof(OutputSource), Roots);
    }

    // Why: a type with no variant is one the API and the store accept and nothing can build; two variants for one type
    // would be read back as whichever the store met first.
    [TestMethod]
    public void EachTypeOfAUnion_HasExactlyOneVariant()
    {
        foreach (var root in Roots)
        {
            var types = Enum.GetValues(root.BaseType!.GetGenericArguments()[0]).Cast<object>().Select(value => value.ToString()!);
            var variants = VariantsOf(root).Select(variant => (Variant: variant.Name, Type: TypeOf(variant).ToString()!)).ToList();

            Assert.AreSequenceEqual(
                types.Order(StringComparer.Ordinal).ToList(),
                variants.Select(variant => variant.Type).Order(StringComparer.Ordinal).ToList(),
                $"{root.Name}: {string.Join(", ", variants.Select(variant => $"{variant.Variant} is {variant.Type}"))}");
        }
    }

    // Why: a variant is stored as what its constructor takes and rebuilt through it. A parameter naming no property of
    // its type is a field lost on the way through the store; a second constructor leaves the store to guess.
    [TestMethod]
    public void EachVariant_AndWhatItHolds_IsBuiltFromWhatItSaysOfItself()
    {
        var problems = new List<string>();
        var seen = new HashSet<Type>();
        var pending = new Queue<Type>(Roots.SelectMany(VariantsOf));

        while (pending.TryDequeue(out var type))
        {
            if (!seen.Add(type))
                continue;

            if (Roots.Any(root => root.IsAssignableFrom(type)) && !type.IsSealed)
                problems.Add($"{type.Name} is not sealed");

            var constructors = type.GetConstructors();

            if (constructors.Length != 1)
            {
                problems.Add($"{type.Name} has {constructors.Length} public constructors");
                continue;
            }

            foreach (var parameter in constructors[0].GetParameters())
            {
                var property = type.GetProperty(
                    parameter.Name!, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

                if (property is null || property.PropertyType != parameter.ParameterType)
                    problems.Add($"{type.Name}({parameter.Name}) names no {parameter.ParameterType.Name} property of it");

                foreach (var held in Held(parameter.ParameterType).Where(held => !seen.Contains(held)))
                    pending.Enqueue(held);
            }
        }

        Assert.IsEmpty(problems, string.Join("; ", problems));
    }

    /// <summary>
    /// The domain values a parameter of <paramref name="type"/> holds: itself, an element, a nullable's value — or, for a
    /// value with a record per case that is not a union of its own, each case, since each is what gets built. A closed
    /// set — no public constructor, a static <c>Parse</c>, as <c>PolicyFact</c> is — is stored by its key and read back
    /// through <c>Parse</c>, so it holds nothing to build.
    /// </summary>
    private static IEnumerable<Type> Held(Type type)
    {
        var inner = Nullable.GetUnderlyingType(type) ?? type;

        if (inner.IsGenericType)
            return inner.GetGenericArguments().SelectMany(Held);

        if (inner is not { IsClass: true } || inner.Assembly != DomainAssembly || Roots.Any(root => root == inner))
            return [];

        if (inner.GetConstructors().Length == 0 && inner.GetMethod("Parse", [typeof(string)]) is { IsStatic: true })
            return [];

        return inner.IsAbstract
            ? DomainAssembly.GetTypes().Where(candidate => !candidate.IsAbstract && inner.IsAssignableFrom(candidate))
            : [inner];
    }
}
