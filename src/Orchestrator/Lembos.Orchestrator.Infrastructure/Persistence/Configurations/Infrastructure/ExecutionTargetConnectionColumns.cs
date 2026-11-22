using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

/// <summary>The column every type of target shares, because it says the same thing in each: its emulator.</summary>
internal static class ExecutionTargetConnectionColumns
{
    public static void ConfigureEmulatorUrl<TConnection>(this ComplexPropertyBuilder<TConnection> connection)
        where TConnection : ExecutionTargetConnection =>
        connection.Property(value => value.EmulatorUrl).HasColumnName("EmulatorUrl").HasMaxLength(2048);
}
