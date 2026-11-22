using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class AwsAccountTargetConfiguration : IEntityTypeConfiguration<AwsAccountTarget>
{
    public void Configure(EntityTypeBuilder<AwsAccountTarget> builder)
    {
        builder.ComplexProperty(target => target.Connection, connection =>
        {
            connection.Property(value => value.AccountId).HasColumnName("AccountId").HasMaxLength(64);
            connection.Property(value => value.Partition)
                .HasColumnName("AwsPartition").HasConversion<string>().HasMaxLength(32);
            connection.Property(value => value.UsePathStyle).HasColumnName("UsePathStyle");
            connection.ConfigureEmulatorUrl();
        });

        builder.OwnsOne(target => target.StateBucket, bucket =>
        {
            bucket.Property(value => value.BucketName).HasColumnName("StateBucketName").HasMaxLength(256);
            bucket.Property(value => value.Region).HasColumnName("StateBucketRegion").HasMaxLength(64);
        });
    }
}
