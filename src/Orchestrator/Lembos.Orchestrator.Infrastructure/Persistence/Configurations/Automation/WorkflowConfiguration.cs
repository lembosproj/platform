using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

/// <summary>
/// A workflow's definition and its attempts' headers (ADR012). What one group did in one attempt is a
/// <see cref="GroupExecution"/>'s, in a table of its own, so a worker reporting a step never writes this row.
/// </summary>
internal sealed class WorkflowConfiguration : IEntityTypeConfiguration<Workflow>
{
    public void Configure(EntityTypeBuilder<Workflow> builder)
    {
        builder.ToTable("Workflows");
        builder.HasKey(workflow => workflow.Id);
        builder.ConfigureAuditSlot();

        // One table, a type per workflow type, told apart by the type each already stores.
        builder.Property(workflow => workflow.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasDiscriminator(workflow => workflow.Type)
            .HasValue<CheckConnectionWorkflow>(WorkflowType.CheckConnection)
            .HasValue<InspectModuleWorkflow>(WorkflowType.InspectModule)
            .HasValue<InspectChartWorkflow>(WorkflowType.InspectChart)
            .HasValue<ProvisionWorkflow>(WorkflowType.Provision)
            .HasValue<ReleaseWorkflow>(WorkflowType.Release)
            .HasValue<TeardownWorkflow>(WorkflowType.Teardown)
            .HasValue<DrainWorkflow>(WorkflowType.Drain)
            .HasValue<DraftVersionPreviewWorkflow>(WorkflowType.DraftVersionPreview)
            .HasValue<DriftCheckWorkflow>(WorkflowType.DriftCheck);

        // A ref rather than a foreign key: what the work is about lives in another module, and the record of the work
        // outlives it.
        builder.Property(workflow => workflow.Subject)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasMaxLength(128).IsRequired();

        builder.HasMany(workflow => workflow.Groups)
            .WithOne()
            .HasForeignKey(group => group.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Workflow.Groups));

        // The base's numbered versions are the attempts; the workflow's own names for them are views of that one list.
        builder.HasMany(workflow => workflow.Versions)
            .WithOne()
            .HasForeignKey(attempt => attempt.OwnerEntityId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.UseFieldAccess(nameof(Workflow.Versions));
        builder.Ignore(workflow => workflow.Attempts);
        builder.Ignore(workflow => workflow.LatestAttempt);
        builder.Ignore(workflow => workflow.IsRunning);

        // What a second ask for the same work looks up first: the latest of one type about one subject.
        builder.HasIndex(workflow => new { workflow.Subject, workflow.Type, workflow.CreatedAt });
    }
}
