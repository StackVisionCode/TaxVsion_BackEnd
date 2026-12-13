using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Infrastructure.Persistence.Configurations;

public sealed class PushDeviceTokenConfiguration : IEntityTypeConfiguration<PushDeviceToken>
{
    public void Configure(EntityTypeBuilder<PushDeviceToken> builder)
    {
        builder.ToTable("PushDeviceTokens");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.UserId).IsRequired();
        builder.Property(t => t.Platform).HasConversion<string>().HasMaxLength(10).IsRequired();
        // F3-01 (CA-21): el token va cifrado (cabe el cifrado de 400 caracteres) y los índices usan su huella.
        builder.Property(t => t.Token).HasMaxLength(1024).IsRequired();
        builder.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
        builder.Property(t => t.DeviceId).HasMaxLength(128);
        builder.Property(t => t.IsActive).IsRequired();
        builder.Property(t => t.RegisteredAtUtc).IsRequired();

        // Un token es unico por tenant — reinstalaciones/reasignaciones reactivan
        // la fila existente (ver PushDeviceToken.Reactivate) en vez de duplicar.
        builder.HasIndex(t => new { t.TenantId, t.TokenHash }).IsUnique();
        builder.HasIndex(t => new
        {
            t.TenantId,
            t.UserId,
            t.IsActive,
        });
        // La última alta gana entre oficinas: busca el mismo token fuera de la oficina del alta.
        builder.HasIndex(t => t.TokenHash);
    }
}
