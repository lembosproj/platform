using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class CloudflareAccountTargetConfiguration : IEntityTypeConfiguration<CloudflareAccountTarget>
{
    // The account in the column an AWS account's id is in: a target is one or the other.
    public void Configure(EntityTypeBuilder<CloudflareAccountTarget> builder) =>
        builder.ComplexProperty(target => target.Connection, connection =>
        {
            connection.Property(value => value.AccountId).HasColumnName("AccountId").HasMaxLength(64);
            connection.ConfigureEmulatorUrl();
        });
}
