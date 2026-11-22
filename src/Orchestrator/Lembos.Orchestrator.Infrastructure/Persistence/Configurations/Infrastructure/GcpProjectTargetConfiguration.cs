using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class GcpProjectTargetConfiguration : IEntityTypeConfiguration<GcpProjectTarget>
{
    public void Configure(EntityTypeBuilder<GcpProjectTarget> builder)
    {
        builder.ComplexProperty(target => target.Connection, connection =>
        {
            connection.Property(value => value.ProjectId).HasColumnName("ProjectId").HasMaxLength(64);
            connection.Property(value => value.UniverseDomain).HasColumnName("UniverseDomain").HasMaxLength(253);
            connection.ConfigureEmulatorUrl();
        });

        builder.OwnsOne(target => target.StateBucket, bucket =>
        {
            bucket.Property(value => value.BucketName).HasColumnName("GcsStateBucketName").HasMaxLength(63);
            // The one part always said: an optional owned value is found by a column that is never null.
            bucket.Property(value => value.Location).HasColumnName("GcsStateLocation").HasMaxLength(64).IsRequired();
        });
    }
}
