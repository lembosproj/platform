using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class InstanceSpecVersionConfiguration : IEntityTypeConfiguration<InstanceSpecVersion>
{
    public void Configure(EntityTypeBuilder<InstanceSpecVersion> builder)
    {
        builder.ToTable("InstanceSpecVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.VersionTag).HasMaxLength(64).IsRequired();
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.ContentHash).HasMaxLength(128);
        builder.Property(version => version.Description).HasMaxLength(4000);
        builder.Property(version => version.DeprecationReason).HasMaxLength(1000);
        builder.Property(version => version.WithdrawalReason).HasMaxLength(1000);
        // Indexed because it answers "which specs run this blueprint version" — the question a platform team asks
        // before retiring one.
        builder.Property(version => version.BlueprintVersionRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("BlueprintVersionRef")
            .HasMaxLength(128)
            .IsRequired();

        builder.HasIndex(version => version.BlueprintVersionRef)
            .HasDatabaseName("IX_InstanceSpecVersions_BlueprintVersionRef");

        builder.Property(version => version.Intent)
            .HasConversion(
                new ValueObjectConverters.PlacementIntentConverter(),
                new ValueObjectConverters.PlacementIntentComparer())
            .HasColumnName("PlacementIntent");

        builder.Property(version => version.ReleaseGraph)
            .HasConversion(
                new ValueObjectConverters.ReleaseGraphConverter(),
                new ValueObjectConverters.ReleaseGraphComparer())
            .HasColumnName("ReleaseGraph");

        // Real columns rather than a blob: deletion protection is the field a decommission path has to
        // read before it does anything, and a guard nobody can query is one nobody can audit either.
        builder.OwnsOne(version => version.Retention, retention =>
        {
            retention.Property(value => value.DeletionProtected)
                .HasColumnName("RetentionDeletionProtected");
            retention.Property(value => value.OrphanGrace)
                .HasColumnName("RetentionOrphanGrace");
            retention.Property(value => value.SnapshotBeforeDecommission)
                .HasColumnName("RetentionSnapshotBeforeDecommission");
            retention.Ignore(value => value.PermitsDecommission);
        });

        // A table rather than a converted column, unlike Ports and ResourceNeeds above. The reason
        // is the reference target: "which spec versions read this resource" has to be an indexed
        // lookup, and a collection serialised into one column cannot be indexed on a field inside
        // it. That query is the whole reason a reference is stored as a typed pointer rather than
        // as the string it was written as, so it decides the storage.
        builder.HasMany(version => version.InputValues)
            .WithOne()
            .HasForeignKey(value => value.OwnerVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(InstanceSpecVersion.InputValues));

        builder.HasIndex(version => new { version.OwnerEntityId, version.VersionTag })
            .IsUnique()
            .HasDatabaseName("IX_InstanceSpecVersions_OwnerEntityId_VersionTag");
    }
}
