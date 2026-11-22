using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Fields that a chart's drift check does not count, in one kind of object or in one object. Something other than the
/// release is meant to change them, such as the replicas of a Deployment that an autoscaler scales. A module's rules
/// are <see cref="ResourceDriftIgnore"/>.
/// </summary>
/// <remarks>
/// The blueprint version says this, as an application says Argo CD's <c>ignoreDifferences</c>, because it is knowledge
/// about the chart. A field left out is still shown where it changed, with its rule (see ADR005).
/// </remarks>
public sealed partial record ObjectDriftIgnore
{
    /// <summary>The most rules a chart may have, so a reader can still check the list.</summary>
    public const int MaxRules = 50;

    public const int MaxPaths = 20;

    /// <param name="name">One object of that kind by name. Null for every object of the kind.</param>
    /// <param name="paths">
    /// Each field as a JSON pointer into the object: <c>/spec/replicas</c>, or
    /// <c>/metadata/annotations/example.com~1build</c> for a key holding a slash.
    /// </param>
    public ObjectDriftIgnore(string kind, string? name, IReadOnlyList<string> paths)
    {
        Kind = kind?.Trim() is { Length: > 0 and <= 63 } trimmedKind && KindPattern().IsMatch(trimmedKind)
            ? trimmedKind
            : throw new OrchestratorDomainException(
                $"'{kind}' is not a kind of object. Write it as Kubernetes does: Deployment, ConfigMap.");

        Name = string.IsNullOrWhiteSpace(name)
            ? null
            : name.Trim() is { Length: <= 253 } trimmedName && NamePattern().IsMatch(trimmedName)
                ? trimmedName
                : throw new OrchestratorDomainException(
                    $"'{name}' is not an object's name: lower-case letters, digits, '-' and '.', at most 253.");

        if (paths is null || paths.Count == 0)
            throw new OrchestratorDomainException($"A rule for {Said} names no field to leave out.");

        if (paths.Count > MaxPaths)
            throw new OrchestratorDomainException($"A rule for {Said} names {paths.Count} fields; at most {MaxPaths}.");

        List<string> checkedPaths = [];

        foreach (var path in paths)
        {
            var trimmed = path?.Trim() ?? string.Empty;

            if (trimmed.Length is 0 or > 256 || !PointerPattern().IsMatch(trimmed))
            {
                throw new OrchestratorDomainException(
                    $"'{path}' is not a field: write it as a JSON pointer, '/spec/replicas', with '~1' for a '/' in a key.");
            }

            if (!checkedPaths.Contains(trimmed, StringComparer.Ordinal))
                checkedPaths.Add(trimmed);
        }

        Paths = checkedPaths;
    }

    public string Kind { get; }

    public string? Name { get; }

    public IReadOnlyList<string> Paths { get; }

    /// <summary>Whether it is about the object of <paramref name="kind"/> called <paramref name="name"/>.</summary>
    public bool Covers(string kind, string name) =>
        string.Equals(Kind, kind, StringComparison.Ordinal) && (Name is null || string.Equals(Name, name, StringComparison.Ordinal));

    /// <summary>
    /// A chart's whole list, as a version keeps it: at most <see cref="MaxRules"/>, and one rule for each kind and
    /// name.
    /// </summary>
    public static IReadOnlyList<ObjectDriftIgnore> Checked(IReadOnlyList<ObjectDriftIgnore> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (rules.Count > MaxRules)
            throw new OrchestratorDomainException($"A chart leaves out {rules.Count} rules' worth of fields; at most {MaxRules}.");

        if (rules.GroupBy(rule => (rule.Kind, rule.Name)).FirstOrDefault(same => same.Count() > 1) is { } twice)
            throw new OrchestratorDomainException($"Two rules are for {twice.First().Said}: put their fields in one.");

        return [.. rules];
    }

    /// <summary>What it is about, as a message names it: <c>every Deployment</c>, <c>Deployment 'web'</c>.</summary>
    public string Said => Name is null ? $"every {Kind}" : $"{Kind} '{Name}'";

    public bool Equals(ObjectDriftIgnore? other) =>
        other is not null && Kind == other.Kind && Name == other.Name && Paths.SequenceEqual(other.Paths);

    public override int GetHashCode() => HashCode.Combine(Kind, Name, Paths.Count);

    /// <summary>As the content hash keeps it: <c>Deployment/web /spec/replicas</c>.</summary>
    public override string ToString() => $"{Kind}{(Name is null ? null : $"/{Name}")} {string.Join(' ', Paths)}";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex KindPattern();

    [GeneratedRegex("^[a-z0-9]([-a-z0-9.]*[a-z0-9])?$")]
    private static partial Regex NamePattern();

    /// <summary>A slash before each step; a '~' only as '~0' or '~1'.</summary>
    [GeneratedRegex("^(/([^/~]|~[01])+)+$")]
    private static partial Regex PointerPattern();
}
