using Lembos.Core.Authorization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("Roles");
        builder.HasKey(role => role.Id);

        builder.Property(role => role.Name).HasMaxLength(200).IsRequired();
        builder.Property(role => role.Description).HasMaxLength(4000);
        builder.Property(role => role.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(role => role.IsBuiltIn).IsRequired();
        builder.Property(role => role.ConcurrencyToken).IsConcurrencyToken();

        builder.HasIndex(role => role.Name).IsUnique();

        // Permissions are a closed set defined in code, not rows: there is no permission table to join
        // to, because a permission exists only because something checks it.
        builder.Ignore(role => role.Permissions);
        builder.Property<List<Permission>>("_permissions")
            .HasColumnName("Permissions")
            .HasConversion(new ValueObjectConverters.PermissionListConverter(), new ValueObjectConverters.PermissionListComparer())
            .IsRequired();

        builder.HasOne(role => role.CreatedBy)
            .WithMany()
            .HasForeignKey(role => role.CreatedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(role => role.LastModifiedBy)
            .WithMany()
            .HasForeignKey(role => role.LastModifiedById)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(role => role.Status);
    }
}
