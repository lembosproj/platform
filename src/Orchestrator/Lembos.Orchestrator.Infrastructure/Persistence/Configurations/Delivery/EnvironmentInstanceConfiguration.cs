using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class EnvironmentInstanceConfiguration : IEntityTypeConfiguration<EnvironmentInstance>
{
    public void Configure(EntityTypeBuilder<EnvironmentInstance> builder)
    {
        // Each level says what it is built from in one signature, so the foundation and a slot read one pair of columns.
        builder.OwnsOne(instance => instance.Desired, desired =>
        {
            desired.Property(value => value.EnvironmentVersionRef)
                .HasConversion(new ValueObjectConverters.EntityRefConverter())
                .HasColumnName("DesiredEnvironmentVersionRef").HasMaxLength(128).IsRequired();
            desired.Property(value => value.Signature).HasColumnName("DesiredSignature").HasMaxLength(80);
            desired.Property(value => value.BlueprintVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("DesiredBlueprintVersionRef").HasMaxLength(128);
            desired.Property(value => value.InputsJson).HasColumnName("DesiredInputs");
        });
        builder.Navigation(instance => instance.Desired).IsRequired();

        builder.OwnsOne(instance => instance.Observed, observed =>
        {
            observed.Property(value => value.EnvironmentVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("ObservedEnvironmentVersionRef").HasMaxLength(128);
            observed.Property(value => value.Signature).HasColumnName("ObservedSignature").HasMaxLength(80);
            observed.Property(value => value.BlueprintVersionRef)
                .HasConversion(new ValueObjectConverters.NullableEntityRefConverter())
                .HasColumnName("ObservedBlueprintVersionRef").HasMaxLength(128);
            observed.Property(value => value.InputsJson).HasColumnName("ObservedInputs");
            observed.Property(value => value.Health)
                .HasColumnName("ObservedHealth").HasConversion<string>().HasMaxLength(32).IsRequired();
            observed.Property(value => value.ReportedBy).HasColumnName("ObservedReportedBy").HasMaxLength(256);
            observed.Ignore(value => value.IsAbsent);
        });
        builder.Navigation(instance => instance.Observed).IsRequired();
    }
}
