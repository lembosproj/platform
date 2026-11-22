using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

/// <summary>
/// The state the platform keeps, one row per address: which object is which version, and the lock. The bytes are in the
/// store, encrypted (ADR013).
/// </summary>
internal sealed class StateFileConfiguration : IEntityTypeConfiguration<StateFile>
{
    public void Configure(EntityTypeBuilder<StateFile> builder)
    {
        builder.ToTable("StateFiles");
        builder.HasKey(file => file.Id);

        // The address is what a group names it by, and every request finds it by: one per address,
        // whoever made it first.
        builder.Property(file => file.Address).HasMaxLength(256).IsRequired();
        builder.HasIndex(file => file.Address).IsUnique();

        // Never more than it keeps, and always read whole, so one JSON column.
        builder.Ignore(file => file.Versions);
        builder.Ignore(file => file.Latest);
        builder.Property<List<StateVersion>>("_versions")
            .HasColumnName("Versions")
            .HasConversion(
                new ValueObjectConverters.StateVersionListConverter(),
                new ValueObjectConverters.StateVersionListComparer())
            .IsRequired();

        builder.OwnsOne(file => file.Lock, held =>
        {
            held.Property(value => value.Id).HasColumnName("LockId").HasMaxLength(128).IsRequired();
            held.Property(value => value.Info).HasColumnName("LockInfo").HasMaxLength(4000).IsRequired();
            held.Property(value => value.HolderId).HasColumnName("LockHolderId");
            held.Property(value => value.LockedAt).HasColumnName("LockedAt");
        });

        builder.Property(file => file.ConcurrencyToken).IsConcurrencyToken();
    }
}
