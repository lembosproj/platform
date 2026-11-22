using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

/// <summary>What an inspect holds beyond every workflow's: the level it reads, and the import it carries.</summary>
internal sealed class InspectWorkflowConfiguration : IEntityTypeConfiguration<InspectWorkflow>
{
    public void Configure(EntityTypeBuilder<InspectWorkflow> builder)
    {
        builder.Property(inspect => inspect.Level).HasConversion<string>().HasMaxLength(16);
        builder.Ignore(inspect => inspect.ImportInactive);

        builder.OwnsOne(inspect => inspect.Import, import =>
        {
            import.Property(value => value.Inputs).HasColumnName("ImportsInputs");
            import.Property(value => value.Outputs).HasColumnName("ImportsOutputs");
            import.Property(value => value.ForSource).HasColumnName("ImportForSource").HasMaxLength(4096);
            import.Property(value => value.RequestedById).HasColumnName("ImportRequestedById");
            import.Ignore(value => value.Kinds);
        });
    }
}
