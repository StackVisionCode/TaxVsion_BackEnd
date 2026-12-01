using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Infrastructure.Persistence.Configurations;

/// <summary>Proyección de la marca de correo (SCR-PB): una fila por oficina, mismo criterio de PK que el perfil.</summary>
public sealed class TenantEmailBrandRefConfiguration : IEntityTypeConfiguration<TenantEmailBrandRef>
{
    public void Configure(EntityTypeBuilder<TenantEmailBrandRef> builder)
    {
        builder.ToTable("TenantEmailBrandRefs");
        builder.HasKey(r => r.TenantId);
        builder.Property(r => r.TenantId).ValueGeneratedNever();
        builder.Property(r => r.Version).IsRequired();
        builder.Property(r => r.PrimaryColor).HasMaxLength(7);
        builder.Property(r => r.AccentColor).HasMaxLength(7);
        builder.Property(r => r.HeaderStyle).HasMaxLength(20).IsRequired();
        builder.Property(r => r.SignatureLine).HasMaxLength(TenantEmailBrandRef.SignatureLineMaxLength);
        builder.Property(r => r.FooterNote).HasMaxLength(TenantEmailBrandRef.FooterNoteMaxLength);
        builder.Property(r => r.UpdatedAtUtc).IsRequired();
    }
}
