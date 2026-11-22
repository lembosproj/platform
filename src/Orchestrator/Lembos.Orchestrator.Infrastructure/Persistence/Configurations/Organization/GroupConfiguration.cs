using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class GroupConfiguration : IEntityTypeConfiguration<Group>
{
    public void Configure(EntityTypeBuilder<Group> builder)
    {
        builder.ToTable("Groups");
        builder.HasKey(group => group.Id);

        builder.Property(group => group.Name).HasMaxLength(200).IsRequired();
        builder.Property(group => group.Description).HasMaxLength(4000);
        builder.Property(group => group.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(group => group.ConcurrencyToken).IsConcurrencyToken();

        builder.HasIndex(group => group.Name).IsUnique();

        builder.Ignore(entity => entity.Tags);
        builder.Ignore(entity => entity.Links);
        builder.Property<List<string>>("_tags")
            .HasColumnName("Tags")
            .HasConversion(new ValueObjectConverters.StringListConverter(), new ValueObjectConverters.StringListComparer())
            .IsRequired();
        builder.Property<List<EntityLink>>("_links")
            .HasColumnName("Links")
            .HasConversion(new ValueObjectConverters.EntityLinkListConverter(), new ValueObjectConverters.EntityLinkListComparer())
            .IsRequired();

        builder.HasOne(group => group.CreatedBy)
            .WithMany()
            .HasForeignKey(group => group.CreatedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(group => group.LastModifiedBy)
            .WithMany()
            .HasForeignKey(group => group.LastModifiedById)
            .OnDelete(DeleteBehavior.Restrict);

        // The hierarchy has one writer, ChangeParent, because that is the only end where the cycle check
        // can be applied. ChildGroups is the read side of the same edge.
        builder.HasOne(group => group.ParentGroup)
            .WithMany(group => group.ChildGroups)
            .HasForeignKey(group => group.ParentGroupId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.UseFieldAccess(nameof(Group.ChildGroups));

        builder.HasMany(group => group.Members)
            .WithMany(user => user.Groups)
            .UsingEntity(join => join.ToTable("GroupMembers"));
        builder.UseFieldAccess(nameof(Group.Members));

        builder.HasIndex(group => group.ParentGroupId);
        builder.HasIndex(group => group.Status);
    }
}
