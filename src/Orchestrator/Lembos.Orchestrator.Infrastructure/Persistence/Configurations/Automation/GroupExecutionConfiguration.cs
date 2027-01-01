using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

/// <summary>
/// What one group did in one attempt. It is a root beside its workflow with a concurrency token of its own (ADR012), so
/// workers that report on parallel groups write neither the workflow's row nor each other's.
/// </summary>
internal sealed class GroupExecutionConfiguration : IEntityTypeConfiguration<GroupExecution>
{
    public void Configure(EntityTypeBuilder<GroupExecution> builder)
    {
        builder.ToTable("GroupExecutions");
        builder.HasKey(execution => execution.Id);
        builder.ConfigureAuditSlot();

        builder.Property(execution => execution.WorkflowType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(execution => execution.Attempt).IsRequired();
        builder.Property(execution => execution.GroupKey).HasMaxLength(64).IsRequired();
        builder.Property(execution => execution.Subject)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();
        builder.Property(execution => execution.Interruptions).IsRequired();
        builder.Property(execution => execution.InstanceId);
        builder.Property(execution => execution.HoldsInstance).IsRequired();
        builder.Property(execution => execution.GroupType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(execution => execution.Grace);
        builder.Property(execution => execution.NotBefore);
        builder.Property(execution => execution.CancellationReason).HasMaxLength(1000);
        builder.Property(execution => execution.CancelRequestedAt);
        builder.Property(execution => execution.AwaitsDependency)
            .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
            .HasMaxLength(128);
        builder.Ignore(execution => execution.IsAtRest);
        builder.Ignore(execution => execution.Status);
        builder.Ignore(execution => execution.IsEnded);
        builder.Ignore(execution => execution.IsReached);
        builder.Ignore(execution => execution.HasPassed);

        // Gone with its workflow: what a group did means nothing once nothing defines the group. A key without a
        // navigation, so loading or saving an execution never reaches the workflow's row.
        builder.HasOne<Workflow>()
            .WithMany()
            .HasForeignKey(execution => execution.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(execution => execution.Steps)
            .WithOne()
            .HasForeignKey(StepExecutionConfiguration.GroupExecutionIdColumn)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(GroupExecution.Steps));

        // What the attempt imports into its tool's state, read whole with the execution. Executions made before imports
        // existed import nothing, so the column fills them with an empty list.
        builder.Property<List<ResourceImport>>("_imports")
            .HasColumnName(nameof(GroupExecution.Imports))
            .HasConversion(new ValueObjectConverters.ResourceImportListConverter(), new ValueObjectConverters.ResourceImportListComparer())
            .HasDefaultValueSql("'[]'")
            .IsRequired();
        builder.Ignore(execution => execution.Imports);

        // One per group per attempt; its leading columns are what "every group execution of this attempt" narrows by.
        builder.HasIndex(execution => new { execution.WorkflowId, execution.Attempt, execution.GroupKey }).IsUnique();

        // What the end of a component's or resource's work asks for: the destinations waiting for it to be built.
        builder.HasIndex(execution => execution.AwaitsDependency);

        // The instance lease (ADR012): at most one group execution holds an instance, so a second one reaching it is
        // refused when it is saved, however close together the two were asked for.
        builder.HasIndex(execution => execution.InstanceId)
            .IsUnique()
            .HasFilter("\"HoldsInstance\"")
            .HasDatabaseName(InstanceLeaseIndex);

        // The newest work at an instance, which every page that shows a placement asks for.
        builder.HasIndex(execution => new { execution.InstanceId, execution.CreatedAt }).IsDescending(false, true);
    }

    /// <summary>
    /// The index that a second holder of an instance breaks. The refusal it becomes names the instance.
    /// </summary>
    public const string InstanceLeaseIndex = "IX_GroupExecutions_InstanceLease";
}
