using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    // ── Values with one shape per type ──

    /// <summary>
    /// How every <see cref="PolymorphicValueObject{TType}"/> is stored: its <c>type</c>, and what its variant's one
    /// public constructor takes. It is read back through that constructor, so its rules are checked again (ADR003).
    /// </summary>
    /// <remarks>
    /// One shape for every union, so a new variant needs nothing here, and a guard test round-trips every one. What a
    /// variant computes is never stored, so it always matches the current code. A provider requirement's case is also
    /// computed, so a requirement alone is stored as read and sorted on load.
    /// </remarks>
    internal static JsonSerializerOptions PolymorphicJson { get; } = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new JsonStringEnumConverter(), new ProviderRequirementJson(), new EntityRefJson(), new PolicyFactJson() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { StoreWhatTheConstructorTakes, DiscriminateByType } }
    };

    /// <summary>
    /// A reference inside a value, written as every reference column writes it (<c>execution-target:…</c>).
    /// </summary>
    private sealed class EntityRefJson : JsonConverter<EntityRef>
    {
        public override EntityRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            EntityRef.Parse(reader.GetString() ?? throw new JsonException("A reference is written as a string."));

        public override void Write(Utf8JsonWriter writer, EntityRef value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    internal sealed class PolymorphicConverter<T>() : ValueConverter<T, string>(
        value => JsonSerializer.Serialize(value, PolymorphicJson),
        json => JsonSerializer.Deserialize<T>(json, PolymorphicJson)!)
        where T : class;

    /// <summary>Compares by the record's own equality. A variant is immutable, so its snapshot is itself.</summary>
    internal sealed class PolymorphicComparer<T>() : ValueComparer<T>(
        (left, right) => object.Equals(left, right),
        value => value.GetHashCode(),
        value => value)
        where T : class;

    /// <summary><see cref="PolymorphicConverter{T}"/> for a column that a version may leave empty.</summary>
    internal sealed class NullablePolymorphicConverter<T>() : ValueConverter<T?, string?>(
        value => value == null ? null : JsonSerializer.Serialize(value, PolymorphicJson),
        json => json == null ? null : JsonSerializer.Deserialize<T>(json, PolymorphicJson))
        where T : class;

    internal sealed class NullablePolymorphicComparer<T>() : ValueComparer<T?>(
        (left, right) => object.Equals(left, right),
        value => value == null ? 0 : value.GetHashCode(),
        value => value)
        where T : class;

    private static readonly Assembly DomainAssembly = typeof(PolymorphicValueObject<>).Assembly;

    /// <summary>
    /// A domain value's other members are computed from what its constructor takes, so only that is stored.
    /// </summary>
    private static void StoreWhatTheConstructorTakes(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object || info.Type.Assembly != DomainAssembly || info.Type.IsAbstract)
            return;

        var taken = info.Type.GetConstructors()
            .SingleOrDefault()?
            .GetParameters()
            .Select(parameter => parameter.Name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        foreach (var property in info.Properties.Where(property => !taken.Contains(property.Name)).ToList())
            info.Properties.Remove(property);
    }

    /// <summary>
    /// Writes and reads a union by its variant's <c>Type</c>, unless a converter of its own handles it.
    /// </summary>
    private static void DiscriminateByType(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object || Variants(info.Type) is not { Count: > 0 } variants)
            return;

        info.PolymorphismOptions = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = "type",
            UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization
        };

        foreach (var (type, discriminator) in variants)
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, discriminator));
    }

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<(Type Type, string Discriminator)>> VariantsOf = new();

    /// <summary>
    /// The sealed variants of a union rooted at <paramref name="root"/>, each with its <c>Type</c>, read from an
    /// instance made without a constructor. Empty for a type that roots no union.
    /// </summary>
    internal static IReadOnlyList<(Type Type, string Discriminator)> Variants(Type root) =>
        VariantsOf.GetOrAdd(root, static candidate =>
            candidate.IsAbstract && UnionTypeOf(candidate) is not null
                ? [
                    .. DomainAssembly.GetTypes()
                        .Where(type => type is { IsAbstract: false } && candidate.IsAssignableFrom(type))
                        .Select(type => (type, Discriminator(type)))
                        .OrderBy(variant => variant.Item2, StringComparer.Ordinal)
                ]
                : []);

    /// <summary>
    /// The <c>TType</c> of the <see cref="PolymorphicValueObject{TType}"/> that <paramref name="type"/> derives from.
    /// </summary>
    internal static Type? UnionTypeOf(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current is { IsGenericType: true } && current.GetGenericTypeDefinition() == typeof(PolymorphicValueObject<>))
                return current.GetGenericArguments()[0];
        }

        return null;
    }

    private static string Discriminator(Type variant) =>
        variant.GetProperty(nameof(PolymorphicValueObject<DayOfWeek>.Type))!
            .GetValue(RuntimeHelpers.GetUninitializedObject(variant))!
            .ToString()!;
}
