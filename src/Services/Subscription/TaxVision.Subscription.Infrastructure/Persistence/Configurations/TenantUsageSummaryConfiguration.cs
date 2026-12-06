using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class TenantUsageSummaryConfiguration : IEntityTypeConfiguration<TenantUsageSummary>
{
    public void Configure(EntityTypeBuilder<TenantUsageSummary> builder)
    {
        builder.ToTable("TenantUsageSummaries");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TenantId).IsRequired();
        builder.Property(s => s.Key).HasMaxLength(TenantUsageReading.KeyMaxLength).IsRequired();
        builder.Property(s => s.PeriodKey).HasMaxLength(TenantUsageReading.PeriodKeyMaxLength).IsRequired();
        builder.Property(s => s.PeriodStartUtc).IsRequired();
        builder.Property(s => s.Used).IsRequired();
        builder.Property(s => s.Reserved).IsRequired();
        builder.Property(s => s.Sequence).IsRequired();
        builder.Property(s => s.MeasuredAtUtc).IsRequired();

        // Una fila por oficina, clave y período; la carrera de dos primeras lecturas la resuelve este índice.
        builder
            .HasIndex(s => new
            {
                s.TenantId,
                s.Key,
                s.PeriodKey,
            })
            .IsUnique();

        // V2-F9-L02: uso global de plataforma (último período de cada oficina por clave) sin leer la tabla entera.
        builder
            .HasIndex(s => new
            {
                s.Key,
                s.TenantId,
                s.PeriodStartUtc,
            })
            .IncludeProperties(s => s.Used)
            .HasDatabaseName("IX_TenantUsageSummaries_Key_TenantId_PeriodStartUtc");
    }
}
