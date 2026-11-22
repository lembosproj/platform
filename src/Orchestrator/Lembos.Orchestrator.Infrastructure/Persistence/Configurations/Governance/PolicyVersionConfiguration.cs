using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Governance;

internal sealed class PolicyVersionConfiguration : IEntityTypeConfiguration<PolicyVersion>
{
    public void Configure(EntityTypeBuilder<PolicyVersion> builder)
    {
        builder.ToTable("PolicyVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.VersionTag).HasMaxLength(64).IsRequired();
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.Enforcement).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(version => version.EvaluationPhase).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.ExternalEvaluatorRef).HasMaxLength(512);
        builder.Property(version => version.ReleaseQueue).HasConversion<string>().HasMaxLength(16);
        builder.Property(version => version.ContentHash).HasMaxLength(128);
        builder.Property(version => version.Description).HasMaxLength(4000);
        builder.Property(version => version.DeprecationReason).HasMaxLength(1000);
        builder.Property(version => version.WithdrawalReason).HasMaxLength(1000);

        // Rules are evaluated as a set, always all of them together, and a published version's content is
        // immutable — so there is nothing to gain from rows and a join per evaluation to lose. Each is stored as its
        // type, with only that type's fields (ADR003).
        builder.Ignore(version => version.Rules);
        builder.Property<List<PolicyRule>>("_rules")
            .HasColumnName("Rules")
            .HasConversion(new ValueObjectConverters.PolicyRuleListConverter(), new ValueObjectConverters.PolicyRuleListComparer())
            .IsRequired();

        // Conditions are rules in shape and are read the same way, whole, on every evaluation.
        builder.Ignore(version => version.Conditions);
        builder.Property<List<PolicyRule>>("_conditions")
            .HasColumnName("Conditions")
            .HasConversion(new ValueObjectConverters.PolicyRuleListConverter(), new ValueObjectConverters.PolicyRuleListComparer())
            .IsRequired();

        // Two columns rather than JSON: optional as a whole, and nothing else is ever asked of it.
        builder.OwnsOne(version => version.ApprovalRequirement, approval =>
        {
            approval.Property(requirement => requirement.Approvers).HasColumnName("RequiredApprovals");
            approval.Property(requirement => requirement.Scope).HasColumnName("ApproverScope").HasConversion<string>().HasMaxLength(32);
        });

        builder.HasIndex(version => new { version.OwnerEntityId, version.VersionTag })
            .IsUnique()
            .HasDatabaseName("IX_PolicyVersions_OwnerEntityId_VersionTag");

        // Evaluation loads active policies for one phase, so that is what is indexed.
        builder.HasIndex(version => new { version.Status, version.EvaluationPhase });
    }
}
