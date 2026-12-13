using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de las aceptaciones personales: un índice único por persona y versión, y disparador de solo agregar.</summary>
public sealed class UserTermsAcceptanceConfiguration : IEntityTypeConfiguration<UserTermsAcceptance>
{
    public const string AppendOnlyTrigger = "TR_UserTermsAcceptances_AppendOnly";

    public void Configure(EntityTypeBuilder<UserTermsAcceptance> builder)
    {
        // Con disparador, EF no usa OUTPUT al insertar.
        builder.ToTable("UserTermsAcceptances", table => table.HasTrigger(AppendOnlyTrigger));
        builder.HasKey(acceptance => acceptance.Id);
        builder.Property(acceptance => acceptance.TenantId).IsRequired();
        builder.Property(acceptance => acceptance.ActorType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(acceptance => acceptance.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder
            .Property(acceptance => acceptance.TermsVersion)
            .HasMaxLength(UserTermsAcceptance.VersionMaxLength)
            .IsRequired();
        builder.Property(acceptance => acceptance.ContentHash).HasMaxLength(64).IsRequired();
        builder
            .Property(acceptance => acceptance.Locale)
            .HasMaxLength(UserTermsAcceptance.LocaleMaxLength)
            .IsRequired();
        builder
            .Property(acceptance => acceptance.AcceptedFromIp)
            .HasColumnName("IpAddress")
            .HasMaxLength(UserTermsAcceptance.IpAddressMaxLength);
        builder.Property(acceptance => acceptance.UserAgent).HasMaxLength(UserTermsAcceptance.UserAgentMaxLength);
        builder.Property(acceptance => acceptance.DeviceName).HasMaxLength(UserTermsAcceptance.DeviceNameMaxLength);

        // Dos clics a la vez no dejan dos pruebas de lo mismo; también sirve al estado de cada persona.
        builder
            .HasIndex(acceptance => new
            {
                acceptance.TenantId,
                acceptance.UserId,
                acceptance.TermsVersionId,
            })
            .IsUnique();
        // Conteos por versión del Legal Center.
        builder.HasIndex(acceptance => acceptance.TermsVersionId);
        // CP-19: el job de retención busca las filas de oficinas purgadas.
        builder.HasIndex(acceptance => acceptance.TenantPurgedAtUtc).HasFilter("[TenantPurgedAtUtc] IS NOT NULL");
    }
}
