using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Infrastructure.Persistence.Configurations;

public sealed class TenantProfileRefConfiguration : IEntityTypeConfiguration<TenantProfileRef>
{
    public void Configure(EntityTypeBuilder<TenantProfileRef> builder)
    {
        builder.ToTable("TenantProfileRefs");
        builder.HasKey(r => r.TenantId);
        builder.Property(r => r.TenantId).ValueGeneratedNever();

        builder.Property(r => r.Name).HasMaxLength(200).IsRequired();
        builder.Property(r => r.SubDomain).HasMaxLength(100).IsRequired();
        builder.Property(r => r.UpdatedAtUtc).IsRequired();

        // Perfil de la oficina. La dirección cabe entera: Tenant no acota estado/ZIP fuera de EE. UU.
        builder.Property(r => r.DisplayName).HasMaxLength(200);
        builder.Property(r => r.PostalAddress).HasMaxLength(1000);
        builder.Property(r => r.ProfileVersion).IsRequired();
        // SCR-PB: contacto para el pie de la marca de correo.
        builder.Property(r => r.Phone).HasMaxLength(40);
        builder.Property(r => r.ContactEmail).HasMaxLength(254);
        builder.Property(r => r.Website).HasMaxLength(500);
        builder.Property(r => r.BookingUrl).HasMaxLength(500);
        builder.Ignore(r => r.SignatureName);
    }
}
