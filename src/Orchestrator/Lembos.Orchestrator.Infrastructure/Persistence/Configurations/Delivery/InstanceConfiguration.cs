using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;

internal sealed class InstanceConfiguration : IEntityTypeConfiguration<Instance>
{
    public void Configure(EntityTypeBuilder<Instance> builder)
    {
        builder.ToTable("Instances");
        builder.HasKey(instance => instance.Id);
        builder.ConfigureOwnershipAndAudit();

        // One table for every instance, told apart by the type each already stores. What two types say alike —
        // the slot's name, the pins asked for and found — shares a column, so a reader asks one table one question.
        builder.Property(instance => instance.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasDiscriminator(instance => instance.Type)
            .HasValue<ComponentInstance>(InstanceType.Component)
            .HasValue<ResourceInstance>(InstanceType.Resource)
            .HasValue<SlotInstance>(InstanceType.Slot)
            .HasValue<FoundationInstance>(InstanceType.Foundation);

        builder.Property(instance => instance.Lifecycle).HasConversion<string>().HasMaxLength(32).IsRequired();

        // A ref rather than an FK: the environment's slots live inside the Environment aggregate.
        builder.Property(instance => instance.EnvironmentRef)
            .HasConversion(new ValueObjectConverters.EntityRefConverter())
            .HasColumnName("EnvironmentRef").HasMaxLength(128).IsRequired();

        builder.Ignore(instance => instance.IsOutOfDate);
        builder.Ignore(instance => instance.IsLive);

        // What stood here, as one JSON list: read and written whole with its instance, never queried row by row.
        builder.Ignore(instance => instance.Deployments);
        builder.Ignore(instance => instance.Deployment);
        builder.Property<List<Deployment>>("_deployments")
            .HasColumnName("Deployments")
            .HasConversion(
                new ValueObjectConverters.DeploymentListConverter(),
                new ValueObjectConverters.DeploymentListComparer())
            .IsRequired();

        builder.HasIndex(instance => instance.Type);
        builder.HasIndex(instance => instance.EnvironmentRef);
        // Reconciliation asks for live instances ordered by when they were last observed.
        builder.HasIndex(instance => new { instance.Lifecycle, instance.ObservedAt });
    }
}
