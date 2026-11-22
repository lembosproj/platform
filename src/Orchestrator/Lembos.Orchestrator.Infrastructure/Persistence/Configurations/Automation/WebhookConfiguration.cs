using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;

internal sealed class WebhookConfiguration : IEntityTypeConfiguration<Webhook>
{
    public void Configure(EntityTypeBuilder<Webhook> builder)
    {
        builder.ToTable("Webhooks");
        builder.HasKey(webhook => webhook.Id);
        builder.ConfigureOwnershipAndAudit();

        builder.Property(webhook => webhook.Name).HasMaxLength(Webhook.NameMaxLength).IsRequired();
        builder.Property(webhook => webhook.Url).HasMaxLength(Webhook.UrlMaxLength).IsRequired();
        builder.Property(webhook => webhook.Connection).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(webhook => webhook.ConnectionMessage).HasMaxLength(Webhook.ConnectionMessageMaxLength);
        builder.Ignore(webhook => webhook.IsConnected);

        // The key it is signed with is a credential the group owns; restricted, so the key cannot go while its webhook
        // still posts with it.
        builder.HasOne<Credential>()
            .WithMany()
            .HasForeignKey(webhook => webhook.SigningKeyId)
            .OnDelete(DeleteBehavior.Restrict);

        // A closed set, written as its names: what a webhook is sent is a list read whole, never queried into.
        builder.Ignore(webhook => webhook.EventTypes);
        builder.Property<List<string>>("_eventTypes")
            .HasColumnName("EventTypes")
            .HasConversion(
                new ValueConverter<List<string>, string>(
                    types => string.Join(',', types),
                    column => column.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()),
                new ValueComparer<List<string>>(
                    (left, right) => left!.SequenceEqual(right!),
                    types => types.Aggregate(0, (hash, type) => HashCode.Combine(hash, type)),
                    types => types.ToList()))
            .HasMaxLength(2048)
            .IsRequired();

        // Converted lists rather than join tables, for the same reason: publishing loads a group's webhooks whole and
        // asks each whether it wants an event, and nothing narrows by them in SQL (ADR020). Not foreign keys either — an
        // environment or component removed leaves an id that simply never matches again.
        builder.Ignore(webhook => webhook.EnvironmentIds);
        builder.Property<List<Guid>>("_environmentIds")
            .HasColumnName("EnvironmentIds")
            .HasConversion(new ValueObjectConverters.GuidListConverter(), new ValueObjectConverters.GuidListComparer())
            .IsRequired();
        builder.Ignore(webhook => webhook.SubjectIds);
        builder.Property<List<EntityRef>>("_subjectIds")
            .HasColumnName("SubjectIds")
            .HasConversion(new ValueObjectConverters.EntityRefListConverter(), new ValueObjectConverters.EntityRefListComparer())
            .IsRequired();
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("WebhookDeliveries");
        builder.HasKey(delivery => delivery.Id);

        builder.Property(delivery => delivery.EventId).HasMaxLength(WebhookDelivery.EventIdMaxLength).IsRequired();
        builder.Property(delivery => delivery.EventType).HasMaxLength(WebhookDelivery.EventTypeMaxLength).IsRequired();
        builder.Property(delivery => delivery.Body).IsRequired();
        builder.Property(delivery => delivery.SubjectType).HasMaxLength(WebhookDelivery.SubjectTypeMaxLength).IsRequired();
        builder.Property(delivery => delivery.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(delivery => delivery.LastError).HasMaxLength(WebhookDelivery.ErrorMaxLength);

        // A webhook's log goes with it.
        builder.HasOne<Webhook>()
            .WithMany()
            .HasForeignKey(delivery => delivery.WebhookId)
            .OnDelete(DeleteBehavior.Cascade);

        // One per webhook per event: what makes publishing an event again owe nothing twice.
        builder.HasIndex(delivery => new { delivery.EventId, delivery.WebhookId }).IsUnique();
        builder.HasIndex(delivery => new { delivery.WebhookId, delivery.CreatedAt });
        builder.HasIndex(delivery => delivery.CreatedAt);
    }
}
