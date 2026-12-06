using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Infrastructure.Persistence.Configurations;

public sealed class NotificationLogConfiguration : IEntityTypeConfiguration<NotificationLog>
{
    public void Configure(EntityTypeBuilder<NotificationLog> builder)
    {
        builder.ToTable("NotificationLogs");
        builder.HasKey(log => log.Id);
        builder.Property(log => log.TenantId).IsRequired();
        builder.Property(log => log.Channel).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(log => log.Recipient).HasMaxLength(320).IsRequired();
        builder.Property(log => log.Subject).HasMaxLength(200).IsRequired();
        builder.Property(log => log.Kind).HasMaxLength(64).HasDefaultValue(string.Empty).IsRequired();
        builder.Property(log => log.TemplateKey).HasMaxLength(64).IsRequired();
        builder.Property(log => log.Status).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(log => log.Error).HasMaxLength(512);
        builder.Property(log => log.CorrelationId).HasMaxLength(128);
        builder.Property(log => log.CreatedAtUtc).IsRequired();
        // SCR-PD: evidencia del envío.
        builder.Property(log => log.SenderPolicy).HasMaxLength(20);
        builder.Property(log => log.BrandVersion);
        builder.Property(log => log.RenderedVariables).HasMaxLength(NotificationLog.MaxRenderedVariablesLength);
        builder.Property(log => log.RowVersion).IsRowVersion();

        builder.HasIndex(log => new { log.TenantId, log.CreatedAtUtc });
        // La purga de retención recorre todas las oficinas por fecha.
        builder.HasIndex(log => log.CreatedAtUtc);
        // NR-17: la purga de la demo pública busca por plantilla y fecha.
        builder.HasIndex(log => new { log.TemplateKey, log.CreatedAtUtc });
        builder.HasIndex(log => new { log.TenantId, log.Status });
        builder.HasIndex(log => log.RelatedEventId);
        builder.HasIndex(log => new
        {
            log.TenantId,
            log.RelatedEventId,
            log.Kind,
            log.Channel,
            log.Recipient,
        });
    }
}
