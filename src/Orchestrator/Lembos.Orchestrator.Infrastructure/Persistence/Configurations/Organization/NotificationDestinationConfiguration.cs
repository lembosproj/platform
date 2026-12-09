using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Organization;

internal sealed class NotificationDestinationConfiguration : IEntityTypeConfiguration<NotificationDestination>
{
    public void Configure(EntityTypeBuilder<NotificationDestination> builder)
    {
        builder.ToTable("NotificationDestinations");
        builder.HasKey(destination => destination.Id);

        builder.Property(destination => destination.OwnerType).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(destination => destination.OwnerId).IsRequired();
        builder.Property(destination => destination.Address)
            .HasConversion(
                new ValueObjectConverters.PolymorphicConverter<NotificationAddress>(),
                new ValueObjectConverters.PolymorphicComparer<NotificationAddress>())
            .IsRequired();
        builder.Ignore(destination => destination.Channel);
        builder.Property(destination => destination.Connection).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(destination => destination.CodeHash).HasMaxLength(64);
        builder.Property(destination => destination.CodePostedIn).HasMaxLength(NotificationDelivery.PostedMaxLength);
        builder.Property(destination => destination.CodePostedAs).HasMaxLength(NotificationDelivery.PostedMaxLength);
        builder.Property(destination => destination.ConcurrencyToken).IsConcurrencyToken();
        builder.Ignore(destination => destination.IsConnected);

        // A closed set, written as its names: a topic exists because the map raises it, not because a row says so.
        builder.Ignore(destination => destination.Topics);
        builder.Property<List<NotificationTopic>>("_topics")
            .HasColumnName("Topics")
            .HasConversion(
                new ValueConverter<List<NotificationTopic>, string>(
                    topics => string.Join(',', topics),
                    column => column.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(Enum.Parse<NotificationTopic>)
                        .ToList()),
                new ValueComparer<List<NotificationTopic>>(
                    (left, right) => left!.SequenceEqual(right!),
                    topics => topics.Aggregate(0, (hash, topic) => HashCode.Combine(hash, topic)),
                    topics => topics.ToList()))
            .HasMaxLength(512)
            .IsRequired();

        // One per owner and address, the address's type saying its channel. A person's own email is written the same way
        // every time, so two made at once — the default, owed for two subjects in the same moment — collide rather than
        // send every message twice. A chat address carries its name, which a handler leaves out when it compares.
        builder.HasIndex(destination => new { destination.OwnerType, destination.OwnerId, destination.Address })
            .IsUnique();

        builder.HasOne(destination => destination.CreatedBy).WithMany().HasForeignKey(destination => destination.CreatedById)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(destination => destination.LastModifiedBy).WithMany().HasForeignKey(destination => destination.LastModifiedById)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NotificationDeliveryConfiguration : IEntityTypeConfiguration<NotificationDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDelivery> builder)
    {
        builder.ToTable("NotificationDeliveries");
        builder.HasKey(delivery => delivery.Id);

        builder.Property(delivery => delivery.Topic).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(delivery => delivery.Title).HasMaxLength(Notification.TitleMaxLength).IsRequired();
        builder.Property(delivery => delivery.Summary).HasMaxLength(Notification.SummaryMaxLength).IsRequired();
        builder.Property(delivery => delivery.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(delivery => delivery.LastError).HasMaxLength(NotificationDelivery.ErrorMaxLength);
        builder.Property(delivery => delivery.Scope).HasMaxLength(Notification.ScopeMaxLength);
        builder.Property(delivery => delivery.PostedIn).HasMaxLength(NotificationDelivery.PostedMaxLength);
        builder.Property(delivery => delivery.PostedAs).HasMaxLength(NotificationDelivery.PostedMaxLength);
        builder.Property(delivery => delivery.Settlement).HasMaxLength(Notification.SettlementMaxLength);

        builder.OwnsOne(delivery => delivery.Opens, page =>
        {
            page.Property(value => value.Type).HasColumnName("OpensType").HasMaxLength(64).IsRequired();
            page.Property(value => value.Id).HasColumnName("OpensId").IsRequired();
            page.Property(value => value.Name).HasColumnName("OpensName").HasMaxLength(256);
            page.Property(value => value.Slot).HasColumnName("OpensSlot").HasMaxLength(128);
            page.Property(value => value.GroupExecutionId).HasColumnName("OpensGroupExecutionId");
            page.Property(value => value.ReleaseId).HasColumnName("OpensReleaseId");
            page.Property(value => value.Version).HasColumnName("OpensVersion").HasMaxLength(128);
        });
        builder.Navigation(delivery => delivery.Opens).IsRequired();

        // One per destination per audit entry: what makes a delivery run again owe nothing twice.
        builder.HasIndex(delivery => new { delivery.AuditEntryId, delivery.DestinationId }).IsUnique();
        builder.HasIndex(delivery => new { delivery.DestinationId, delivery.CreatedAt });

        // An answer finds what was posted about its question by it.
        builder.HasIndex(delivery => delivery.Scope);
    }
}
