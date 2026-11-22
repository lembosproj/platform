using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Infrastructure;

internal sealed class ExecutionTargetConfiguration : IEntityTypeConfiguration<ExecutionTarget>
{
    public void Configure(EntityTypeBuilder<ExecutionTarget> builder)
    {
        builder.ToTable("ExecutionTargets");
        builder.HasKey(target => target.Id);
        builder.ConfigureQualifiedName("ExecutionTargets");
        builder.ConfigureOwnershipAndAudit();

        // Provider is derived from Type, so it is computed rather than stored — two columns that
        // could disagree about what a target is would be one column too many.
        builder.Ignore(target => target.Provider);
        builder.Ignore(target => target.Rules);

        builder.Property(target => target.Type).HasConversion<string>().HasMaxLength(64).IsRequired();
        builder.Property(target => target.Description).HasMaxLength(4000);
        builder.Property(target => target.Status).HasConversion<string>().HasMaxLength(32).IsRequired();

        // How it is authenticated to: its credential's method, or the exchange through its parent's.
        builder.Property(target => target.Method)
            .HasColumnName("CredentialMethod").HasConversion<string>().HasMaxLength(64).IsRequired();

        // Observations, so they sit beside the content rather than in it.
        builder.Property(target => target.VerificationStatus)
            .HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(target => target.VerifiedAt);
        builder.Property(target => target.VerificationMessage).HasMaxLength(2000);
        builder.Ignore(target => target.IsVerified);
        builder.Property(target => target.CheckRequestedAt);
        builder.Ignore(target => target.IsCheckPending);

        builder.Ignore(target => target.Capabilities);
        builder.Property<List<string>>("_capabilities")
            .HasColumnName("Capabilities")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();

        // One table for every type, told apart by the type: a target is one type for its life. Its connection is its
        // type's, mapped with the type (AwsAccountTargetConfiguration and the four beside it), as columns shared where
        // two types say the same thing.
        builder.HasDiscriminator(target => target.Type)
            .HasValue<AwsAccountTarget>(ExecutionTargetType.AwsAccount)
            .HasValue<AzureSubscriptionTarget>(ExecutionTargetType.AzureSubscription)
            .HasValue<GcpProjectTarget>(ExecutionTargetType.GcpProject)
            .HasValue<KubernetesClusterTarget>(ExecutionTargetType.KubernetesCluster)
            .HasValue<CloudflareAccountTarget>(ExecutionTargetType.CloudflareAccount);

        // Where it came from, as the one of its two halves that is set: columns, since targets are found by them. Not
        // indexed until EF indexes a complex property's column (EF Core 11); the table holds an installation's targets.
        builder.Ignore(target => target.Origin);
        builder.Ignore(target => target.IsGenerated);

        // An id rather than a foreign key, as references between aggregates are: a credential going is refused while a
        // target in service names it, by the command that knows which targets those are (ADR011).
        builder.ComplexProperty(target => target.Registered, registered =>
        {
            registered.Property(origin => origin.CredentialId).HasColumnName("CredentialId");
            registered.Property(origin => origin.CredentialCloud).HasColumnName("CredentialCloud").HasMaxLength(253);
        });

        builder.ComplexProperty(target => target.Generated, generated =>
        {
            generated.Property(origin => origin.Parent)
                .HasConversion(new ValueObjectConverters.EntityRefConverter())
                .HasColumnName("ParentRef").HasMaxLength(128);
            generated.Property(origin => origin.GeneratedBy)
                .HasConversion(new ValueObjectConverters.EntityRefConverter())
                .HasColumnName("GeneratedByRef").HasMaxLength(128);
            generated.Property(origin => origin.EnvironmentId).HasColumnName("GeneratedForEnvironmentId");
            generated.Property(origin => origin.SlotName).HasColumnName("GeneratedForSlotName").HasMaxLength(63);
        });

        builder.HasIndex(target => target.Type);
        builder.HasIndex(target => target.Status);
    }
}
