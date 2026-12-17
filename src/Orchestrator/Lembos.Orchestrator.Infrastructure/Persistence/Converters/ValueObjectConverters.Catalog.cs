using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    internal sealed class DocumentationFileListConverter() : ValueConverter<List<DocumentationFile>, string>(
        files => JsonSerializer.Serialize(files, Json),
        json => JsonSerializer.Deserialize<List<DocumentationFile>>(json, Json) ?? new List<DocumentationFile>());

    internal sealed class DocumentationFileListComparer() : ValueComparer<List<DocumentationFile>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        files => files.Aggregate(0, (hash, file) => HashCode.Combine(hash, file.GetHashCode())),
        files => files.ToList());

    private sealed record LinkRecord(string Url, string? Title, string? Icon, string? Type);

    internal sealed class EntityLinkListConverter() : ValueConverter<List<EntityLink>, string>(
        links => JsonSerializer.Serialize(
            links.Select(link => new LinkRecord(link.Url, link.Title, link.Icon, link.Type)), Json),
        json => (JsonSerializer.Deserialize<List<LinkRecord>>(json, Json) ?? new List<LinkRecord>())
            .Select(record => new EntityLink(record.Url, record.Title, record.Icon, record.Type))
            .ToList());

    internal sealed class EntityLinkListComparer() : ValueComparer<List<EntityLink>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        links => links.Aggregate(0, (hash, link) => HashCode.Combine(hash, link.GetHashCode())),
        links => links.ToList());

    private sealed record DependencyRecord(string Type, string TargetType, Guid TargetId);

    internal sealed class CatalogDependencyListConverter() : ValueConverter<List<CatalogDependency>, string>(
        dependencies => JsonSerializer.Serialize(
            dependencies.Select(dependency => new DependencyRecord(
                dependency.Type.ToString(), dependency.Target.Type, dependency.Target.Id)), Json),
        json => (JsonSerializer.Deserialize<List<DependencyRecord>>(json, Json) ?? new List<DependencyRecord>())
            .Select(record => new CatalogDependency(
                Enum.Parse<CatalogDependencyType>(record.Type),
                EntityRef.To(record.TargetType, record.TargetId)))
            .ToList());

    internal sealed class CatalogDependencyListComparer() : ValueComparer<List<CatalogDependency>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        dependencies => dependencies.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        dependencies => dependencies.ToList());
}
