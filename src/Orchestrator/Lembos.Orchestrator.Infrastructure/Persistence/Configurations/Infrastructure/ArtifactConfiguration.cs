using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class ArtifactConfiguration : IEntityTypeConfiguration<Artifact>
{
    public void Configure(EntityTypeBuilder<Artifact> builder)
    {
        builder.ToTable("Artifacts");
        builder.HasKey(artifact => artifact.Id);
        builder.ConfigureOwnershipAndAudit();

        builder.Property(artifact => artifact.Repository).HasMaxLength(512).IsRequired();
        builder.Property(artifact => artifact.Digest).HasMaxLength(256).IsRequired();
        builder.Property(artifact => artifact.Tag).HasMaxLength(256);
        builder.Property(artifact => artifact.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(artifact => artifact.QuarantineReason).HasMaxLength(1000);
        builder.Property(artifact => artifact.PublishedAt).IsRequired();

        // The component this was built from, held as a ref rather than an FK: Artifact belongs to
        // Infrastructure and Component to Catalog, so the reference crosses a module boundary.
        builder.Property(artifact => artifact.ComponentRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("ComponentRef")
            .HasMaxLength(128)
            .IsRequired();

        builder.OwnsOne(artifact => artifact.Provenance, provenance =>
        {
            provenance.Property(value => value.SourceRepository).HasColumnName("SourceRepository").HasMaxLength(512).IsRequired();
            provenance.Property(value => value.SourceCommit).HasColumnName("SourceCommit").HasMaxLength(128).IsRequired();
            provenance.Property(value => value.SourceRef).HasColumnName("SourceRef").HasMaxLength(256);
            provenance.Property(value => value.BuildRef).HasColumnName("BuildRef").HasMaxLength(512);
            provenance.Property(value => value.SignatureRef).HasColumnName("SignatureRef").HasMaxLength(512);
            provenance.Property(value => value.SbomRef).HasColumnName("SbomRef").HasMaxLength(512);
        });

        builder.Navigation(artifact => artifact.Provenance).IsRequired();

        // Content identity: the same digest in the same repository is the same artifact, so registering
        // it twice is a conflict. This index is what makes "promote the same bytes" enforceable.
        builder.HasIndex(artifact => new { artifact.Repository, artifact.Digest })
            .IsUnique()
            .HasDatabaseName("IX_Artifacts_Repository_Digest");

        builder.HasIndex(artifact => artifact.ComponentRef);
        builder.HasIndex(artifact => new { artifact.Status, artifact.PublishedAt });
    }
}
