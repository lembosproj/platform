using System.Collections.Concurrent;
using System.Reflection;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The two facts about a read result that every page's watcher needs. They are read from whatever type the
/// generated client made for the result.
/// </summary>
/// <remarks>
/// It uses reflection, and that is a deliberate trade-off. The generated types share no interface. Each
/// operation's result is its own class, so an <c>Id</c> or an <c>Audit.ConcurrencyToken</c> is only a property
/// with a conventional name. The alternatives were an abstract member on every page base, with a hundred pages
/// each writing the same line, or a fragment in every operation. A property that is looked up once per type and
/// cached costs nothing after the first row. A result without the property only gives the watcher less to work
/// with. A list whose rows carry no id follows only its type. An entity without a concurrency token is read again
/// on every announcement, not only on a newer one.
/// </remarks>
internal static class EntityShape
{
    private static readonly ConcurrentDictionary<Type, Func<object, Guid?>> Ids = new();
    private static readonly ConcurrentDictionary<Type, Func<object, long?>> ConcurrencyTokens = new();

    /// <summary>The row's <c>Id</c>, where it has one.</summary>
    public static Guid? IdOf(object? item) =>
        item is null ? null : Ids.GetOrAdd(item.GetType(), IdReader)(item);

    /// <summary>The entity's <c>audit.concurrencyToken</c>, where the operation selected it.</summary>
    public static long? ConcurrencyTokenOf(object? entity) =>
        entity is null ? null : ConcurrencyTokens.GetOrAdd(entity.GetType(), ConcurrencyTokenReader)(entity);

    private static Func<object, Guid?> IdReader(Type type)
    {
        var id = type.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);

        if (id?.PropertyType == typeof(Guid))
            return item => (Guid)id.GetValue(item)!;

        if (id?.PropertyType == typeof(Guid?))
            return item => (Guid?)id.GetValue(item);

        return _ => null;
    }

    private static Func<object, long?> ConcurrencyTokenReader(Type type)
    {
        var audit = type.GetProperty("Audit", BindingFlags.Public | BindingFlags.Instance);
        var token = audit?.PropertyType.GetProperty("ConcurrencyToken", BindingFlags.Public | BindingFlags.Instance);

        if (audit is null || token?.PropertyType != typeof(long))
            return _ => null;

        return entity => audit.GetValue(entity) is { } value ? (long)token.GetValue(value)! : null;
    }
}
