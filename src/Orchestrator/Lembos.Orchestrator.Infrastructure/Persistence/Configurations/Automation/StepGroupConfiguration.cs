using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

internal sealed class StepGroupConfiguration : IEntityTypeConfiguration<StepGroup>
{
    public void Configure(EntityTypeBuilder<StepGroup> builder)
    {
        builder.ToTable("StepGroups");
        builder.HasKey(group => group.Id);

        // One table for every kind, told apart by the type each already stores. A kind's own fields are columns of
        // their own, empty for the other kinds.
        builder.Property(group => group.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasDiscriminator(group => group.Type)
            .HasValue<GateStepGroup>(StepGroupType.Gate)
            .HasValue<ProvisionStepGroup>(StepGroupType.Provision)
            .HasValue<ReleaseStepGroup>(StepGroupType.Release)
            .HasValue<CheckStepGroup>(StepGroupType.Check)
            .HasValue<InspectStepGroup>(StepGroupType.Inspect)
            .HasValue<TeardownStepGroup>(StepGroupType.Teardown)
            .HasValue<DrainStepGroup>(StepGroupType.Drain)
            .HasValue<DestinationStepGroup>(StepGroupType.Destination)
            .HasValue<PreviewStepGroup>(StepGroupType.Preview)
            .HasValue<DriftCheckStepGroup>(StepGroupType.DriftCheck);

        // A release's group is keyed by its node and slot, so two environments' slots of one name never clash.
        builder.Property(group => group.Key).HasMaxLength(160).IsRequired();
        builder.Property(group => group.Label).HasMaxLength(256).IsRequired();
        builder.Property(group => group.Order).IsRequired();

        // Fixed when the workflow is created and read whole with its group, so serialised rather than given a table:
        // an execution names a step by its key, and nothing asks for one apart from its group.
        builder.Ignore(group => group.Holds);
        builder.Ignore(group => group.Steps);
        builder.Property<List<Step>>("_steps")
            .HasColumnName("Steps")
            .HasConversion(new ValueObjectConverters.StepListConverter(), new ValueObjectConverters.StepListComparer())
            .IsRequired();

        builder.Ignore(group => group.DependsOn);
        builder.Property<List<string>>("_dependsOn")
            .HasColumnName("DependsOn")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();

        // A group execution is keyed by its group's key, so two of one key in a workflow would leave it naming either.
        builder.HasIndex(group => new { group.WorkflowId, group.Key }).IsUnique();
    }
}
