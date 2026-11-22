using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class AzureSubscriptionTargetConfiguration : IEntityTypeConfiguration<AzureSubscriptionTarget>
{
    public void Configure(EntityTypeBuilder<AzureSubscriptionTarget> builder)
    {
        builder.ComplexProperty(target => target.Connection, connection =>
        {
            connection.Property(value => value.SubscriptionId).HasColumnName("SubscriptionId").HasMaxLength(64);
            connection.Property(value => value.Cloud).HasColumnName("AzureCloud").HasConversion<string>().HasMaxLength(32);
            connection.ConfigureEmulatorUrl();
        });

        builder.OwnsOne(target => target.StateStorage, storage =>
        {
            storage.Property(value => value.ResourceGroup).HasColumnName("StateResourceGroup").HasMaxLength(90);
            storage.Property(value => value.StorageAccount).HasColumnName("StateStorageAccount").HasMaxLength(24);
            storage.Property(value => value.Container).HasColumnName("StateContainer").HasMaxLength(63);
            // The one part always said: an optional owned value is found by a column that is never null.
            storage.Property(value => value.Location).HasColumnName("StateLocation").HasMaxLength(64).IsRequired();
        });
    }
}
