using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// A store that holds owed workflow starts.
/// </summary>
/// <remarks>
/// Implemented by each service's own <see cref="DbContext"/>. This marker lets the dispatcher and its store be
/// generic over the context, so neither the Orchestrator nor Identity writes a store of its own. Two
/// implementations of one queue would be two places where the claim's ordering rules could drift apart.
/// </remarks>
public interface IWorkflowTriggerContext
{
    /// <summary>The owed starts.</summary>
    DbSet<WorkflowTrigger> WorkflowTriggers { get; }
}

/// <summary>
/// The table's shape, owned here rather than by each service.
/// </summary>
/// <remarks>
/// The dispatcher's claim is raw SQL that names these columns. A service that mapped them differently would
/// compile, migrate, and then fail at runtime on a statement it never wrote. Owning the mapping here makes that
/// impossible.
/// </remarks>
public sealed class WorkflowTriggerConfiguration : IEntityTypeConfiguration<WorkflowTrigger>
{
    /// <summary>The table both services get.</summary>
    public const string TableName = "WorkflowTriggers";

    public void Configure(EntityTypeBuilder<WorkflowTrigger> builder)
    {
        builder.ToTable(TableName);

        builder.HasKey(trigger => trigger.Id);

        // Self-assigned, and it has to be: the id is the workflow id, so the value must be known to the
        // transaction that writes the row rather than to the database that stores it.
        builder.Property(trigger => trigger.Id).ValueGeneratedNever();

        builder.Property(trigger => trigger.PartitionKey).HasMaxLength(256).IsRequired();
        builder.Property(trigger => trigger.WorkflowType).HasMaxLength(256).IsRequired();
        builder.Property(trigger => trigger.WorkflowId).HasMaxLength(512).IsRequired();
        builder.Property(trigger => trigger.TaskQueue).HasMaxLength(128).IsRequired();
        builder.Property(trigger => trigger.Payload).IsRequired();
        builder.Property(trigger => trigger.PayloadType).HasMaxLength(512).IsRequired();
        builder.Property(trigger => trigger.CorrelationId).HasMaxLength(64);
        builder.Property(trigger => trigger.CreatedAt).IsRequired();
        builder.Property(trigger => trigger.Attempts).IsRequired();
        builder.Property(trigger => trigger.LeasedUntil).IsRequired();
        builder.Property(trigger => trigger.LastError).HasMaxLength(2048);

        // The claim's two predicates. Ordering is by Id within a partition and by Id overall, which a v7 key
        // gives for free, so neither index carries a separate sort column.
        builder.HasIndex(trigger => new { trigger.PartitionKey, trigger.Id });
        builder.HasIndex(trigger => new { trigger.LeasedUntil, trigger.Id });

        // The workflow id is derived from the primary key, so this can only be violated by a row written
        // around the factory. Cheap to assert, and the failure it prevents — two rows starting one workflow,
        // one of which is silently swallowed as a duplicate — is invisible.
        builder.HasIndex(trigger => trigger.WorkflowId).IsUnique();
    }
}

/// <summary>Registers the trigger table on a context that holds one.</summary>
public static class WorkflowTriggerModelExtensions
{
    extension(ModelBuilder modelBuilder)
    {
        /// <summary>
        /// Call from <c>OnModelCreating</c>. It is safe to use with <c>ApplyConfigurationsFromAssembly</c>, which
        /// does not find this configuration, because it lives in this assembly, not the caller's.
        /// </summary>
        public ModelBuilder AddWorkflowTriggers()
        {
            modelBuilder.ApplyConfiguration(new WorkflowTriggerConfiguration());
            return modelBuilder;
        }
    }
}
