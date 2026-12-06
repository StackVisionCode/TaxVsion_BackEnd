using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>
/// Registro de incidentes (DV2-22). Las tres tablas son de la oficina de plataforma (filtro fail-closed); la oficina
/// afectada va en <c>OfficeTenantId</c>. Sin borrado en cascada desde fuera: solo la raíz quita una oficina no avisada.
/// </summary>
public sealed class SecurityIncidentConfiguration : IEntityTypeConfiguration<SecurityIncident>
{
    public void Configure(EntityTypeBuilder<SecurityIncident> builder)
    {
        builder.ToTable("SecurityIncidents");
        builder.HasKey(incident => incident.Id);
        builder.Ignore(incident => incident.DomainEvents);
        builder.Ignore(incident => incident.TotalAffected);
        builder.Ignore(incident => incident.FtcNoticeRequired);
        builder.Ignore(incident => incident.FtcDeadlineUtc);

        builder.Property(incident => incident.Title).HasMaxLength(SecurityIncident.MaxTitleLength).IsRequired();
        builder.Property(incident => incident.Severity).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(incident => incident.DataEncryption).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(incident => incident.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(incident => incident.ClosingSummary).HasMaxLength(SecurityIncident.MaxSummaryLength);
        // Dos operadores sobre el mismo incidente: el segundo choca (409).
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder
            .HasMany(incident => incident.Offices)
            .WithOne()
            .HasForeignKey(office => office.IncidentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(incident => incident.Offices).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder
            .HasMany(incident => incident.Notices)
            .WithOne()
            .HasForeignKey(notice => notice.IncidentId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(incident => incident.Notices).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(incident => incident.Status);
        builder.HasIndex(incident => incident.DiscoveredAtUtc);
    }
}

public sealed class SecurityIncidentOfficeConfiguration : IEntityTypeConfiguration<SecurityIncidentOffice>
{
    public void Configure(EntityTypeBuilder<SecurityIncidentOffice> builder)
    {
        builder.ToTable("SecurityIncidentOffices");
        builder.HasKey(office => office.Id);
        // El id lo pone el dominio: una oficina nueva en la colección se inserta, no se actualiza.
        builder.Property(office => office.Id).ValueGeneratedNever();
        builder.Ignore(office => office.IsSettled);
        builder.Ignore(office => office.IsPendingNotice);

        // Conteos por estado como JSON: solo códigos USPS y números.
        builder
            .Property(office => office.AffectedByState)
            .HasColumnName("AffectedCountsByState")
            .HasConversion(
                counts => counts.ToJson(),
                json => AffectedCountByState.FromJson(json),
                new ValueComparer<AffectedCountByState>(
                    (left, right) => left!.Equals(right),
                    counts => counts.GetHashCode(),
                    counts => AffectedCountByState.FromJson(counts.ToJson())
                )
            )
            .HasMaxLength(4000)
            .IsRequired();
        builder.Property(office => office.NoNoticeReason).HasMaxLength(500);

        // Una fila por oficina e incidente; la búsqueda por oficina la usa V2-F3-L02.
        builder.HasIndex(office => new { office.IncidentId, office.OfficeTenantId }).IsUnique();
        builder.HasIndex(office => office.OfficeTenantId);
    }
}

public sealed class SecurityIncidentNoticeConfiguration : IEntityTypeConfiguration<SecurityIncidentNotice>
{
    public void Configure(EntityTypeBuilder<SecurityIncidentNotice> builder)
    {
        builder.ToTable("SecurityIncidentNotices");
        builder.HasKey(notice => notice.Id);
        builder.Property(notice => notice.Id).ValueGeneratedNever();

        builder.Property(notice => notice.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(notice => notice.Reference).HasMaxLength(SecurityIncidentNotice.MaxReferenceLength);
        builder.HasIndex(notice => notice.IncidentId);
    }
}
