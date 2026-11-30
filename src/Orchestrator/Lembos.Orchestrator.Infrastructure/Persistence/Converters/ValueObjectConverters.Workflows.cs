using System.Text.Json;
using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    /// <summary>
    /// One predefined step, as a step group's <c>Steps</c> column holds it, in the order the group runs them.
    /// </summary>
    // Dependencies left out of a row written before steps named any read as none.
    private sealed record StepRecord(string Key, string Type, string Label, List<string>? DependsOn = null);

    internal sealed class StepListConverter() : ValueConverter<List<Step>, string>(
        steps => JsonSerializer.Serialize(
            steps.Select(step => new StepRecord(step.Key, step.Type.ToString(), step.Label, step.DependsOn.ToList())), Json),
        json => (JsonSerializer.Deserialize<List<StepRecord>>(json, Json) ?? new List<StepRecord>())
            .Select(record => new Step(record.Key, Enum.Parse<WorkflowStepType>(record.Type), record.Label, record.DependsOn))
            .ToList());

    internal sealed class StepListComparer() : ValueComparer<List<Step>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        steps => steps.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        steps => steps.ToList());
    /// <summary>
    /// One resource a group execution imports, as its <c>Imports</c> column holds it. <c>Replace</c> defaults to false,
    /// so rows written before it existed read as the plain imports they were.
    /// </summary>
    private sealed record ResourceImportRecord(string Address, string Id, bool Replace = false);

    internal sealed class ResourceImportListConverter() : ValueConverter<List<ResourceImport>, string>(
        imports => JsonSerializer.Serialize(
            imports.Select(import => new ResourceImportRecord(import.Address, import.Id, import.Replace)), Json),
        json => (JsonSerializer.Deserialize<List<ResourceImportRecord>>(json, Json) ?? new List<ResourceImportRecord>())
            .Select(record => new ResourceImport(record.Address, record.Id, record.Replace))
            .ToList());

    internal sealed class ResourceImportListComparer() : ValueComparer<List<ResourceImport>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        imports => imports.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        imports => imports.ToList());
}
