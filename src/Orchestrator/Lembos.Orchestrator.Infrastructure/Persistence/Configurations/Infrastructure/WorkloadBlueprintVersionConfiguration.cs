using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

/// <summary>What only a workload's blueprint version holds, in a column of the versions' one table.</summary>
internal sealed class WorkloadBlueprintVersionConfiguration : IEntityTypeConfiguration<WorkloadBlueprintVersion>
{
    public void Configure(EntityTypeBuilder<WorkloadBlueprintVersion> builder)
    {
        // The environment blueprints a version runs on, by id rather than as a foreign key: naming one is a
        // design statement about the version, and archiving the landing zone must not rewrite published content.
        builder.Ignore(version => version.RunsOn);
        builder.Property<List<Guid>>("_runsOn")
            .HasColumnName("RunsOn")
            .HasConversion(new ValueObjectConverters.GuidListConverter(), new ValueObjectConverters.GuidListComparer())
            .IsRequired();
    }
}
