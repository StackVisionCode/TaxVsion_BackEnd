using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Quotas;

public static class QuotaModelBuilderExtensions
{
    /// <summary>
    /// Mapea <c>QuotaCounters</c> y <c>QuotaReservations</c> en el esquema del servicio que adopta el libro. Se llama
    /// en OnModelCreating, antes de <c>UseUtcDateTimes()</c>, y se crea la migración del servicio.
    /// </summary>
    public static ModelBuilder ApplyQuotaLedger(this ModelBuilder modelBuilder, string? schema = null)
    {
        modelBuilder.Entity<QuotaCounter>(b =>
        {
            b.ToTable("QuotaCounters", schema);
            b.HasKey(c => new
            {
                c.TenantId,
                c.Key,
                c.PeriodKey,
            });
            b.Property(c => c.TenantId).HasColumnName("TenantId").ValueGeneratedNever();
            b.Property(c => c.Key).HasColumnName("Key").HasMaxLength(QuotaReservationRequest.KeyMaxLength);
            b.Property(c => c.PeriodKey)
                .HasColumnName("PeriodKey")
                .HasMaxLength(QuotaReservationRequest.PeriodKeyMaxLength);
            b.Property(c => c.Used).HasColumnName("Used");
            b.Property(c => c.Reserved).HasColumnName("Reserved");
            b.Property(c => c.Sequence).HasColumnName("Sequence");
            b.Property(c => c.UpdatedAtUtc).HasColumnName("UpdatedAtUtc");
        });

        modelBuilder.Entity<QuotaReservation>(b =>
        {
            b.ToTable("QuotaReservations", schema);
            b.HasKey(r => new
            {
                r.TenantId,
                r.Key,
                r.OperationId,
            });
            b.Property(r => r.TenantId).HasColumnName("TenantId").ValueGeneratedNever();
            b.Property(r => r.Key).HasColumnName("Key").HasMaxLength(QuotaReservationRequest.KeyMaxLength);
            b.Property(r => r.OperationId)
                .HasColumnName("OperationId")
                .HasMaxLength(QuotaReservationRequest.OperationIdMaxLength);
            b.Property(r => r.PeriodKey)
                .HasColumnName("PeriodKey")
                .HasMaxLength(QuotaReservationRequest.PeriodKeyMaxLength);
            b.Property(r => r.Amount).HasColumnName("Amount");
            b.Property(r => r.CommittedAmount).HasColumnName("CommittedAmount");
            b.Property(r => r.Status).HasColumnName("Status").HasConversion<string>().HasMaxLength(16);
            b.Property(r => r.ExpiresAtUtc).HasColumnName("ExpiresAtUtc");
            b.Property(r => r.CreatedAtUtc).HasColumnName("CreatedAtUtc");
            b.Property(r => r.ClosedAtUtc).HasColumnName("ClosedAtUtc");
            // Barrido de caducadas sin recorrer la tabla.
            b.HasIndex(r => new { r.Status, r.ExpiresAtUtc });
        });

        return modelBuilder;
    }
}
