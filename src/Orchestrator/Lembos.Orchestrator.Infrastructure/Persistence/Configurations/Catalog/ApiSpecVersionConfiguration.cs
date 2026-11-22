using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Catalog;

internal sealed class ApiSpecVersionConfiguration : IEntityTypeConfiguration<ApiSpecVersion>
{
    public void Configure(EntityTypeBuilder<ApiSpecVersion> builder)
    {
        builder.ToTable("ApiSpecVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.VersionTag).HasMaxLength(64).IsRequired();
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.ContentHash).HasMaxLength(128);
        builder.Property(version => version.Description).HasMaxLength(4000);
        builder.Property(version => version.ContentType).HasMaxLength(128);
        builder.Property(version => version.Url).HasMaxLength(2048);
        builder.Property(version => version.DeprecationReason).HasMaxLength(1000);
        builder.Property(version => version.WithdrawalReason).HasMaxLength(1000);

        // One version tag per Api. A duplicate tag would make "pinned to 2.0.0" ambiguous, which is the
        // one thing a pinned reference must never be.
        builder.HasIndex(version => new { version.OwnerEntityId, version.VersionTag })
            .IsUnique()
            .HasDatabaseName("IX_ApiSpecVersions_OwnerEntityId_VersionTag");
    }
}
