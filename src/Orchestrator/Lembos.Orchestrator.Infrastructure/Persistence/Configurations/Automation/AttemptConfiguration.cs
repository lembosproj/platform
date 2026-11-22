using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

internal sealed class AttemptConfiguration : IEntityTypeConfiguration<Attempt>
{
    public void Configure(EntityTypeBuilder<Attempt> builder)
    {
        builder.ToTable("Attempts");
        builder.HasKey(attempt => attempt.Id);

        builder.Property(attempt => attempt.Sequence).IsRequired();
        builder.Property(attempt => attempt.CreatedAt).IsRequired();
        builder.Property(attempt => attempt.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        // Free text a worker's ending may quote a step's error into, so as long as a step's error may be.
        builder.Property(attempt => attempt.Reason).HasMaxLength(4000);
        builder.Ignore(attempt => attempt.IsRunning);

        // A group execution names its attempt by number, so two of one number in a workflow would leave it naming
        // either.
        builder.HasIndex(attempt => new { attempt.OwnerEntityId, attempt.Sequence }).IsUnique();
    }
}
