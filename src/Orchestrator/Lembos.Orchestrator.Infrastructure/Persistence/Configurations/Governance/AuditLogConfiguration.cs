using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Governance;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLog");
        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.EntityType).HasMaxLength(64).IsRequired();
        builder.Property(entry => entry.EventName).HasMaxLength(128).IsRequired();
        builder.Property(entry => entry.CorrelationId).HasMaxLength(128);
        builder.Property(entry => entry.PayloadType).HasMaxLength(512);
        builder.Property(entry => entry.Description).HasMaxLength(AuditLog.DescriptionMaxLength);
        builder.Property(entry => entry.EntityName).HasMaxLength(AuditLog.EntityNameMaxLength);
        builder.Property(entry => entry.Timestamp).IsRequired();

        builder.HasOne(entry => entry.Actor)
            .WithMany()
            .HasForeignKey(entry => entry.ActorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(entry => entry.ActingAccount)
            .WithMany()
            .HasForeignKey(entry => entry.ActingAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        // An audit entry is a record of what happened, never a source of current state, so it is only
        // ever appended, read back by subject or by time, and removed by age — which the second index
        // serves too, oldest first (ADR003).
        builder.HasIndex(entry => new { entry.EntityId, entry.Timestamp });
        builder.HasIndex(entry => entry.Timestamp);
    }
}
