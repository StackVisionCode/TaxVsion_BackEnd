using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

public sealed class StorageReservationConfiguration : IEntityTypeConfiguration<StorageReservation>
{
    public void Configure(EntityTypeBuilder<StorageReservation> builder)
    {
        builder.ToTable("StorageReservations");
        // El id lo elige otro servicio: solo es único dentro de su oficina.
        builder.HasKey(reservation => new { reservation.TenantId, reservation.Id });
        builder.Property(reservation => reservation.Id).ValueGeneratedNever();
        builder.Property(reservation => reservation.RequestingService).HasMaxLength(64).IsRequired();
        builder.Property(reservation => reservation.RowVersion).IsRowVersion();
        builder.Ignore(reservation => reservation.RemainingBytes);
        builder.HasIndex(reservation => new { reservation.IsActive, reservation.ExpiresAtUtc });
    }
}
