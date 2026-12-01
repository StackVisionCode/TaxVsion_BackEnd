using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Infrastructure.Persistence.Configurations;

/// <summary>Marca de correo de la oficina (SCR-PB): una fila por oficina; la versión es el token de concurrencia.</summary>
public sealed class OfficeEmailBrandingConfiguration : IEntityTypeConfiguration<OfficeEmailBranding>
{
    public void Configure(EntityTypeBuilder<OfficeEmailBranding> builder)
    {
        builder.ToTable("OfficeEmailBrandings");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.TenantId).IsRequired();
        builder.HasIndex(b => b.TenantId).IsUnique();

        builder.Property(b => b.PrimaryColor).HasMaxLength(7);
        builder.Property(b => b.AccentColor).HasMaxLength(7);
        builder.Property(b => b.HeaderStyle).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(b => b.SignatureLine).HasMaxLength(OfficeEmailBranding.SignatureLineMaxLength);
        builder.Property(b => b.FooterNote).HasMaxLength(OfficeEmailBranding.FooterNoteMaxLength);
        builder.Property(b => b.Version).IsConcurrencyToken().IsRequired();
    }
}
