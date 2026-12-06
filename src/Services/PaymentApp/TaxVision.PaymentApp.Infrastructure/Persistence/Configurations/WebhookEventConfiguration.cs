using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Configurations;

public sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    public void Configure(EntityTypeBuilder<WebhookEvent> builder)
    {
        builder.ToTable("WebhookEvents");
        builder.HasKey(webhookEvent => webhookEvent.Id);

        builder
            .Property(webhookEvent => webhookEvent.ProviderCode)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();
        builder.Property(webhookEvent => webhookEvent.ProviderEventId).HasMaxLength(200).IsRequired();
        builder.Property(webhookEvent => webhookEvent.EventType).HasMaxLength(100).IsRequired();
        builder.Property(webhookEvent => webhookEvent.ReceivedAtUtc).IsRequired();
        builder.Property(webhookEvent => webhookEvent.RawPayload).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(webhookEvent => webhookEvent.SignatureHeader).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(webhookEvent => webhookEvent.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(webhookEvent => webhookEvent.ProcessingError).HasMaxLength(2000);
        builder.Property(webhookEvent => webhookEvent.LastOperatorActionKey).HasMaxLength(80);

        builder
            .HasIndex(webhookEvent => new { webhookEvent.ProviderCode, webhookEvent.ProviderEventId })
            .IsUnique()
            .HasDatabaseName("UX_WebhookEvents_ProviderCode_ProviderEventId");

        // Listado de webhooks con problemas de la consola (NEW-PAY-11).
        builder
            .HasIndex(webhookEvent => new { webhookEvent.Status, webhookEvent.ReceivedAtUtc })
            .HasDatabaseName("IX_WebhookEvents_Status_ReceivedAtUtc");
    }
}
