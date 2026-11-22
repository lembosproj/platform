using System.Reflection;
using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

/// <summary>
/// Every domain event says what happened in a sentence of its own.
/// </summary>
/// <remarks>
/// The sentence is what an audit entry reads as, on the audit log and on every Audit tab (ADR003). Each event is
/// built here from sample facts rather than by exercising its aggregate: what is checked is the wording the event
/// writes from what it carries, whatever raised it.
/// </remarks>
[TestClass]
public partial class DomainEventDescriptionTests
{
    private static readonly IReadOnlyList<Type> Events = typeof(IDomainEvent).Assembly
        .GetTypes()
        .Where(type => typeof(IDomainEvent).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false })
        .OrderBy(type => type.Name, StringComparer.Ordinal)
        .ToList();

    // Why: the compiler makes every event implement Describe, and nothing makes it say anything. An event answering
    // an empty string, or its own kebab-case name in other clothes, puts back exactly the entry a reader could not
    // understand without opening the payload — and nothing fails to say so.
    [TestMethod]
    public void EveryEvent_DescribesItselfInMoreThanItsName()
    {
        Assert.IsGreaterThan(150, Events.Count, "Too few domain events were found; this guard has little to check.");

        var silent = new List<string>();

        foreach (var type in Events)
        {
            var (domainEvent, _) = Sample(type);
            var description = domainEvent.Describe();

            if (string.IsNullOrWhiteSpace(description) || Words(description) == Words(domainEvent.EventName))
                silent.Add(type.Name);
        }

        Assert.IsEmpty(silent, $"Events whose description is empty or only their name: {string.Join(", ", silent)}.");
    }

    // Why: the column holds 512 characters, and an entry names nothing by id — an id in the sentence is a fact the
    // reader has to look up, which is what the sentence exists to spare them.
    [TestMethod]
    public void EveryEventsDescription_FitsItsColumn_AndNamesNoId()
    {
        var failures = new List<string>();

        foreach (var type in Events)
        {
            var (domainEvent, ids) = Sample(type);
            var description = domainEvent.Describe();

            if (description.Length > AuditLog.DescriptionMaxLength)
                failures.Add($"{type.Name} is {description.Length} characters");

            if (ids.Any(id => description.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)))
                failures.Add($"{type.Name} names an id: \"{description}\"");
        }

        Assert.IsEmpty(failures, string.Join("; ", failures));
    }

    // Why: the sentence is frozen into the entry, so a description that throws on an event the domain can raise
    // would fail the commit that raised it — the change and its audit entry are one transaction (ADR003).
    [TestMethod]
    public void EveryEvent_DescribesItselfWithItsOptionalFactsMissing()
    {
        var failures = new List<string>();

        foreach (var type in Events)
        {
            try
            {
                _ = Sample(type, sparse: true).Event.Describe();
            }
            catch (Exception exception)
            {
                failures.Add($"{type.Name}: {exception.GetType().Name}");
            }
        }

        Assert.IsEmpty(failures, $"Events that throw when an optional fact is missing: {string.Join(", ", failures)}.");
    }

    // ── Samples ──

    /// <summary>An event of <paramref name="type"/> built from sample facts, and the ids it was given.</summary>
    /// <param name="sparse">Null for every optional fact and empty for every list, the least an event can carry.</param>
    private static (IDomainEvent Event, IReadOnlyList<Guid> Ids) Sample(Type type, bool sparse = false)
    {
        var constructor = type.GetConstructors().OrderByDescending(ctor => ctor.GetParameters().Length).First();
        var ids = new List<Guid>();
        var nullability = new NullabilityInfoContext();

        var arguments = constructor.GetParameters()
            .Select(parameter => Value(parameter, sparse && nullability.Create(parameter).WriteState is NullabilityState.Nullable, ids))
            .ToArray();

        return ((IDomainEvent)constructor.Invoke(arguments), ids);
    }

    private static object? Value(ParameterInfo parameter, bool absent, List<Guid> ids)
    {
        var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;

        if (absent)
            return null;

        if (type == typeof(Guid))
        {
            var id = Guid.CreateVersion7();
            ids.Add(id);
            return id;
        }

        if (type == typeof(string) && parameter.Name is "Desired" or "Observed" or "PreviousDesired" or "NewDesired")
        {
            // A placement's state as it renders: references with ids in them, which a sentence must not repeat.
            var reference = Guid.CreateVersion7();
            ids.Add(reference);
            return $"blueprint=blueprint-version:{reference}, artifact=-, inputs={{\"replicas\":{ids.Count}}}";
        }

        if (type == typeof(string))
            return parameter.Name switch
            {
                "OldStatus" or "PreviousStatus" => "Published",
                "NewStatus" => "Deprecated",
                "Policy" => "Kept for 90 days",
                _ => $"sample {parameter.Name?.ToLowerInvariant()}"
            };

        if (type == typeof(int) || type == typeof(long))
            return Convert.ChangeType(3, type);

        if (type == typeof(bool))
            return true;

        if (type == typeof(DateTimeOffset))
            return new DateTimeOffset(2026, 10, 23, 14, 5, 0, TimeSpan.Zero);

        if (type.IsEnum)
            return Enum.GetValues(type).GetValue(0);

        if (type == typeof(IReadOnlyList<string>))
            return (IReadOnlyList<string>)["first", "second"];

        if (type == typeof(IReadOnlyList<Guid>))
            return (IReadOnlyList<Guid>)[Guid.CreateVersion7()];

        throw new NotSupportedException(
            $"No sample for {parameter.Member.DeclaringType?.Name}'s {parameter.Name}, a {type.Name}; add one here.");
    }

    /// <summary>A phrase reduced to its words, so <c>Component created.</c> and <c>component-created</c> compare equal.</summary>
    private static string Words(string text) =>
        string.Join(' ', NotAWord().Split(text.ToLowerInvariant()).Where(word => word.Length > 0));

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAWord();
}
