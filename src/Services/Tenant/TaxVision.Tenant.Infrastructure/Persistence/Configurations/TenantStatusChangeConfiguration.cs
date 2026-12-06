using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Tenant.Domain;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Infrastructure.Persistence.Configurations;

// Historial de estados de la oficina (V2-F5-L01); hijo del agregado Tenant.
public sealed class TenantStatusChangeConfiguration : IEntityTypeConfiguration<TenantStatusChange>
{
    public void Configure(EntityTypeBuilder<TenantStatusChange> b)
    {
        b.ToTable("TenantStatusChanges");
        b.HasKey(c => c.Id);
        // El id lo pone el dominio: así EF lo inserta aunque la colección no se haya cargado.
        b.Property(c => c.Id).ValueGeneratedNever();
        b.Property(c => c.TenantId).IsRequired();
        b.Property(c => c.FromStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.Property(c => c.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.Property(c => c.Reason).HasMaxLength(500);
        b.Property(c => c.ReasonCode).HasMaxLength(TenantStatusChange.ReasonCodeMaxLength);
        b.Property(c => c.TicketId).HasMaxLength(TenantStatusChange.TicketIdMaxLength);
        b.Property(c => c.ChangedAtUtc).IsRequired();
        b.Property(c => c.TenantVersion).IsRequired();
        b.HasIndex(c => new { c.TenantId, c.ChangedAtUtc });
    }
}
