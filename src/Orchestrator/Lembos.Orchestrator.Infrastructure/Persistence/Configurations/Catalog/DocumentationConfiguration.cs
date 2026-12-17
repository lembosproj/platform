using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

/// <summary>
/// An entity's documentation as one row: its source, the last snapshot's commit and file list, and the last failure.
/// The pages and images themselves are in the transcript store (ADR013).
/// </summary>
internal sealed class DocumentationConfiguration : IEntityTypeConfiguration<Documentation>
{
    public void Configure(EntityTypeBuilder<Documentation> builder)
    {
        builder.ToTable("Documentation");
        builder.HasKey(documentation => documentation.Id);
        builder.ConfigureAuditSlot();

        // A ref rather than a foreign key: the subject is one of six types in two modules. Two columns, so a page of
        // entities finds its documentation by id.
        builder.OwnsOne(documentation => documentation.Subject, subject =>
        {
            subject.Property(value => value.Type).HasColumnName("SubjectType").HasMaxLength(64).IsRequired();
            subject.Property(value => value.Id).HasColumnName("SubjectId").IsRequired();
            subject.HasIndex(value => new { value.Id, value.Type }).IsUnique();
        });
        builder.Navigation(documentation => documentation.Subject).IsRequired();

        builder.OwnsOne(documentation => documentation.Source, source => Source(source, "Source"));

        builder.OwnsOne(documentation => documentation.Snapshot, snapshot =>
        {
            snapshot.Property(value => value.ReadId).HasColumnName("SnapshotReadId").IsRequired();
            snapshot.Property(value => value.Commit).HasColumnName("SnapshotCommit").HasMaxLength(256).IsRequired();
            snapshot.Property(value => value.ReadAt).HasColumnName("SnapshotReadAt").IsRequired();
            snapshot.OwnsOne(value => value.Source, source => Source(source, "Snapshot"));

            snapshot.Ignore(value => value.Files);
            snapshot.Ignore(value => value.Pages);
            snapshot.Ignore(value => value.FirstPage);
            snapshot.Property<List<DocumentationFile>>("_files")
                .HasColumnName("SnapshotFiles")
                .HasConversion(
                    new ValueObjectConverters.DocumentationFileListConverter(),
                    new ValueObjectConverters.DocumentationFileListComparer())
                .IsRequired();
        });

        builder.OwnsOne(documentation => documentation.LastFailure, failure =>
        {
            failure.Property(value => value.Message).HasColumnName("FailureMessage")
                .HasMaxLength(DocumentationReadFailure.MaxMessageLength).IsRequired();
            failure.Property(value => value.FailedAt).HasColumnName("FailedAt").IsRequired();
            failure.OwnsOne(value => value.Source, source => Source(source, "Failure"));
        });

        builder.Ignore(documentation => documentation.IsReading);
    }

    private static void Source<TOwner>(OwnedNavigationBuilder<TOwner, DocumentationSource> source, string prefix)
        where TOwner : class
    {
        source.Property(value => value.Repository).HasColumnName($"{prefix}Repository")
            .HasMaxLength(DocumentationSource.MaxRepositoryLength).IsRequired();
        source.Property(value => value.Ref).HasColumnName($"{prefix}Ref")
            .HasMaxLength(DocumentationSource.MaxRefLength).IsRequired();
        source.Property(value => value.Folder).HasColumnName($"{prefix}Folder")
            .HasMaxLength(DocumentationSource.MaxFolderLength).IsRequired();
    }
}
