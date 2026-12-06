using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>
/// Concesiones de emergencia (DV2-05). Tabla de la oficina de plataforma (filtro fail-closed); la oficina objetivo va
/// en <c>TargetTenantId</c>. Una sola pedida o activa por operador y oficina, también con dos pedidos a la vez.
/// </summary>
public sealed class EmergencyAccessGrantConfiguration : IEntityTypeConfiguration<EmergencyAccessGrant>
{
    public void Configure(EntityTypeBuilder<EmergencyAccessGrant> builder)
    {
        builder.ToTable("EmergencyAccessGrants");
        builder.HasKey(grant => grant.Id);
        builder.Ignore(grant => grant.DomainEvents);
        builder.Ignore(grant => grant.IsOpen);
        builder.Ignore(grant => grant.PermissionCodes);

        builder.Property(grant => grant.Capability).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(grant => grant.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(grant => grant.Reason).HasMaxLength(500).IsRequired();
        builder.Property(grant => grant.TicketId).HasMaxLength(EmergencyAccessGrant.MaxTicketLength);
        builder.Property(grant => grant.DecisionReason).HasMaxLength(500);
        builder.Property(grant => grant.EndReason).HasMaxLength(500);
        // Aprobar y revocar a la vez: el segundo choca (409).
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder
            .HasIndex(grant => new { grant.RequesterUserId, grant.TargetTenantId })
            .IsUnique()
            .HasFilter("[Status] IN ('Requested', 'Active')")
            .HasDatabaseName("UX_EmergencyAccessGrants_Open");
        builder.HasIndex(grant => new { grant.Status, grant.ExpiresAtUtc });
        builder.HasIndex(grant => grant.RequestedAtUtc);
    }
}
