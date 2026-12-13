using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Tenant.Domain.Platform;

namespace TaxVision.Tenant.Infrastructure.Persistence.Configurations;

public sealed class PlatformSettingsConfiguration : IEntityTypeConfiguration<PlatformSettings>
{
    public void Configure(EntityTypeBuilder<PlatformSettings> b)
    {
        b.ToTable("PlatformSettings");
        b.HasKey(x => x.Id);
        // Id fijo (PlatformSettings.SingletonId): si EF lo tratara como generado, un Id ya puesto se
        // guardaría como UPDATE y la fila nunca se insertaría.
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.BrandName).HasMaxLength(PlatformSettings.MaxBrandNameLength).IsRequired();
        b.Property(x => x.LegalName).HasMaxLength(PlatformSettings.MaxLegalNameLength).IsRequired();
        b.Property(x => x.BaseDomain).HasMaxLength(PlatformSettings.MaxHostLength).IsRequired();
        b.Property(x => x.ApiHost).HasMaxLength(PlatformSettings.MaxHostLength).IsRequired();
        b.Property(x => x.SupportEmail).HasMaxLength(PlatformSettings.MaxEmailLength).IsRequired();
        b.Property(x => x.BillingEmail).HasMaxLength(PlatformSettings.MaxEmailLength).IsRequired();
        // Contacto público: opcional.
        b.Property(x => x.ContactEmail).HasMaxLength(PlatformSettings.MaxEmailLength);
        b.Property(x => x.Phone).HasMaxLength(16);
        b.Property(x => x.AddressLine1).HasMaxLength(PlatformContact.MaxLineLength);
        b.Property(x => x.AddressLine2).HasMaxLength(PlatformContact.MaxLineLength);
        b.Property(x => x.AddressCity).HasMaxLength(PlatformContact.MaxCityLength);
        b.Property(x => x.AddressState).HasMaxLength(PlatformContact.MaxStateLength);
        b.Property(x => x.AddressPostalCode).HasMaxLength(PlatformContact.MaxPostalCodeLength);
        b.Property(x => x.AddressCountry).HasMaxLength(2);
        b.Ignore(x => x.Contact);
        // Agente DMCA: opcional.
        b.Property(x => x.DmcaAgentName).HasMaxLength(PlatformDmcaAgent.MaxNameLength);
        b.Property(x => x.DmcaAgentAddress).HasMaxLength(PlatformDmcaAgent.MaxAddressLength);
        b.Property(x => x.DmcaAgentEmail).HasMaxLength(PlatformSettings.MaxEmailLength);
        b.Property(x => x.DmcaAgentPhone).HasMaxLength(PlatformDmcaAgent.MaxPhoneLength);
        b.Ignore(x => x.DmcaAgent);
        b.Property(x => x.TaxId).HasMaxLength(PlatformSettings.MaxTaxIdLength);
        // Dos PUT simultáneos no pueden salir con la misma versión: el segundo falla en vez de pisar.
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.UpdatedAtUtc).IsRequired();
    }
}
