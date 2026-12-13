using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Customer.Domain.FiscalProfiles;

namespace TaxVision.Customer.Infrastructure.Persistence.Configurations;

public sealed class CustomerFiscalProfileConfiguration : IEntityTypeConfiguration<CustomerFiscalProfile>
{
    public void Configure(EntityTypeBuilder<CustomerFiscalProfile> b)
    {
        b.ToTable("CustomerFiscalProfiles");
        b.HasKey(fp => fp.Id);
        b.Property(fp => fp.TenantId).IsRequired();
        b.Property(fp => fp.CustomerId).IsRequired();
        b.Property(fp => fp.SubjectKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        // D-4: null mientras el SSN/EIN está pendiente.
        b.Property(fp => fp.TaxIdentifierCipher).HasColumnType("varbinary(512)");
        b.Property(fp => fp.TaxIdentifierBlindIndex).HasMaxLength(64);
        b.Property(fp => fp.TaxIdentifierLast4).HasMaxLength(4);
        // B-9/X-9: versión de clave del cipher. Default 1 en BD = las filas existentes quedan en la clave/formato
        // de hoy, consistente con los blobs legacy; el sweep las mueve a la actual tras una rotación.
        b.Property(fp => fp.TaxIdentifierKeyVersion).HasDefaultValue((short)1).IsRequired();
        b.Property(fp => fp.FilingStatus).HasConversion<string>().HasMaxLength(30);
        // F3-01 (SP-30): el AGI va cifrado; la columna en claro de antes queda solo hasta que el job la vacíe.
        b.Property(fp => fp.PriorYearAgiCipher).HasColumnType("varbinary(512)");
        b.Property(fp => fp.LegacyPriorYearAgi).HasColumnName("PriorYearAgi").HasColumnType("decimal(18,2)");
        b.Property(fp => fp.IsReturningCustomer).IsRequired();
        b.Property(fp => fp.RefundBankAccountCipher).HasColumnType("varbinary(512)");
        b.Property(fp => fp.RefundBankRoutingCipher).HasColumnType("varbinary(512)");
        b.Property(fp => fp.UpdatedAtUtc).IsRequired();
        b.Property(fp => fp.UpdatedByUserId).IsRequired();

        b.HasIndex(fp => fp.CustomerId).IsUnique();

        // Un mismo SSN/EIN no puede aparecer en dos customers del mismo tenant.
        // El blind index es HMAC-tenant, asi que la unicidad se computa sin exponer texto claro.
        // Los pendientes (null) no cuentan.
        b.HasIndex(fp => new { fp.TenantId, fp.TaxIdentifierBlindIndex })
            .IsUnique()
            .HasFilter("[TaxIdentifierBlindIndex] IS NOT NULL")
            .HasDatabaseName("UX_CustomerFiscalProfiles_Tenant_BlindIndex");
    }
}
