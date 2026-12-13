using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations.Onboarding;

/// <summary>Reserva de código apilada del onboarding — entidad NORMAL (no owned) para que EF trackee
/// correctamente los hijos nuevos agregados a un agregado ya cargado (Added→INSERT). Misma tabla/FK que
/// la versión owned previa; no requiere migración de esquema.</summary>
public sealed class OnboardingCodeReservationConfiguration : IEntityTypeConfiguration<OnboardingCodeReservation>
{
    public void Configure(EntityTypeBuilder<OnboardingCodeReservation> b)
    {
        b.ToTable("OnboardingCodeReservations");
        b.HasKey(r => r.Id);
        // PK asignado por la app (BaseEntity = Guid.NewGuid).
        b.Property(r => r.Id).ValueGeneratedNever();
        b.Property(r => r.OnboardingId).IsRequired();
        b.Property(r => r.BenefitType).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(r => r.CodeHash).HasMaxLength(OnboardingCodeHash.Length);
        b.Property(r => r.CodeDisplay).HasMaxLength(OnboardingCodeReservation.CodeDisplayMaxLength);
        b.Property(r => r.SnapshotHash).HasMaxLength(128).IsRequired();
        // Vencimiento en Growth y referencia de pago de la reserva; null en las guardadas antes.
        b.Property(r => r.ExpiresAtUtc);
        b.Property(r => r.PaymentReferenceId);
        b.Property(r => r.RecurringCurrency).HasMaxLength(3);
        b.Property(r => r.RecurringDuration).HasMaxLength(16);
        b.Ignore(r => r.Recurring);
        b.HasIndex(r => r.CodeReservationId);
        b.HasIndex(r => r.OnboardingId);
    }
}
