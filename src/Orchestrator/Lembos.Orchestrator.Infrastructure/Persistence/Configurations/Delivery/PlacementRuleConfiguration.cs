using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class PlacementRuleConfiguration : IEntityTypeConfiguration<PlacementRule>
{
    public void Configure(EntityTypeBuilder<PlacementRule> builder)
    {
        builder.ToTable("PlacementRules");
        builder.HasKey(rule => rule.Id);
        builder.ConfigureQualifiedName("PlacementRules");
        builder.ConfigureOwnershipAndAudit();

        builder.Property(rule => rule.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(rule => rule.Mode).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(rule => rule.Description).HasMaxLength(4000);
        builder.Property(rule => rule.Priority).IsRequired();

        // Derived from both selectors together, so it is computed rather than stored — a column would
        // be a second answer that could disagree with the resolver's ordering.
        builder.Ignore(rule => rule.Specificity);
        builder.Ignore(rule => rule.Admits);
        builder.Ignore(rule => rule.IsActive);

        builder.OwnsOne(rule => rule.WorkloadSelector, selector =>
        {
            selector.Property(value => value.BusinessDomainRef)
                .HasColumnName("WorkloadBusinessDomainRef")
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasMaxLength(128);
            selector.Property(value => value.SystemRef)
                .HasColumnName("WorkloadSystemRef")
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasMaxLength(128);
            selector.Property(value => value.SubjectRef)
                .HasColumnName("WorkloadSubjectRef")
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasMaxLength(128);
            selector.Property(value => value.OwnerRef)
                .HasColumnName("WorkloadOwnerRef")
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasMaxLength(128);
            selector.Property(value => value.BlueprintType)
                .HasColumnName("WorkloadBlueprintType").HasConversion<string>().HasMaxLength(32);
            selector.Ignore(value => value.IsUnrestricted);
            selector.Ignore(value => value.Specificity);
        });
        builder.Navigation(rule => rule.WorkloadSelector).IsRequired();

        builder.OwnsOne(rule => rule.EnvironmentSelector, selector =>
        {
            selector.Property(value => value.EnvironmentRef)
                .HasColumnName("EnvironmentRef")
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasMaxLength(128);
            selector.Property(value => value.EnvironmentType)
                .HasColumnName("EnvironmentType").HasConversion<string>().HasMaxLength(32);
            selector.Property(value => value.Stage)
                .HasColumnName("EnvironmentStage")
                .HasConversion(new ValueObjectConverters.NullableEnvironmentStageConverter())
                .HasMaxLength(32);
            selector.Ignore(value => value.IsUnrestricted);
            selector.Ignore(value => value.Specificity);
        });
        builder.Navigation(rule => rule.EnvironmentSelector).IsRequired();

        // A list of concrete slots, serialised: nothing asks an indexed question of it — resolution loads
        // the rules and reads each whole. Empty on most rules, including the seeded floor.
        builder.Ignore(rule => rule.AllowedSlots);
        builder.Ignore(rule => rule.RestrictsSlots);
        builder.Property<List<SlotReference>>("_allowedSlots")
            .HasColumnName("AllowedSlots")
            .HasConversion(
                new ValueObjectConverters.SlotReferenceListConverter(),
                new ValueObjectConverters.SlotReferenceListComparer())
            .IsRequired();

        builder.HasIndex(rule => rule.Status);
        builder.HasIndex(rule => rule.Priority);
    }
}
