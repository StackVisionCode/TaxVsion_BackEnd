using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Connectors.Domain.Sending;

namespace TaxVision.Connectors.Infrastructure.Persistence.Configurations;

/// <summary>Recibos de idempotencia del envío por el buzón (SCR-PC): una clave por buzón, sin duplicados.</summary>
public sealed class OutboundSendReceiptConfiguration : IEntityTypeConfiguration<OutboundSendReceipt>
{
    public void Configure(EntityTypeBuilder<OutboundSendReceipt> builder)
    {
        builder.ToTable("OutboundSendReceipts");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.TenantId).IsRequired();
        builder.Property(r => r.AccountId).IsRequired();
        builder.Property(r => r.IdempotencyKey).HasMaxLength(OutboundSendReceipt.MaxKeyLength).IsRequired();
        builder.Property(r => r.Automated).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(r => r.CreatedAtUtc).IsRequired();
        builder.Property(r => r.ProviderMessageId).HasMaxLength(500);
        builder.Property(r => r.ProviderThreadId).HasMaxLength(500);
        builder.Property(r => r.InternetMessageId).HasMaxLength(500);

        builder
            .HasIndex(r => new
            {
                r.TenantId,
                r.AccountId,
                r.IdempotencyKey,
            })
            .IsUnique();
        // Tope diario y limpieza por buzón y fecha.
        builder.HasIndex(r => new { r.AccountId, r.CreatedAtUtc });
    }
}
