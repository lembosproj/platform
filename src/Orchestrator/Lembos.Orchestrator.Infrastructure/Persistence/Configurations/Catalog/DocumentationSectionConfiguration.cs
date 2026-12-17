using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Docs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

/// <summary>
/// The documentation's search index. On Postgres, its migration adds a <c>tsvector</c> column, <c>Search</c>, with a
/// GIN index, and the trigger that makes it from <see cref="DocumentationSection.IndexedText"/> in the row's language
/// and empties that before the row is written. The model maps none of them, since only search's own SQL reads them
/// (ADR021).
/// </summary>
internal sealed class DocumentationSectionConfiguration : IEntityTypeConfiguration<DocumentationSection>
{
    public void Configure(EntityTypeBuilder<DocumentationSection> builder)
    {
        builder.ToTable("DocumentationSections");
        builder.HasKey(section => section.Id);

        builder.Property(section => section.SubjectType).HasMaxLength(64).IsRequired();
        builder.Property(section => section.Path).HasMaxLength(1024).IsRequired();
        builder.Property(section => section.PageTitle).HasMaxLength(512).IsRequired();
        builder.Property(section => section.Heading).HasMaxLength(512);
        builder.Property(section => section.Anchor).HasMaxLength(512);
        builder.Property(section => section.Language).HasMaxLength(32).IsRequired();

        builder.HasIndex(section => section.DocumentationId);

        // Gone with the documentation, so a removed entity's documentation leaves nothing to find.
        builder.HasOne<Documentation>()
            .WithMany()
            .HasForeignKey(section => section.DocumentationId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
