using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Tenant.Domain.RateLimiting;

namespace TaxVision.Tenant.Infrastructure.Persistence.Configurations;

public sealed class TenantPlanCodeProjectionConfiguration : IEntityTypeConfiguration<TenantPlanCodeProjection>
{
    public void Configure(EntityTypeBuilder<TenantPlanCodeProjection> builder)
    {
        builder.ToTable("TenantPlanCodeProjections");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.TenantId).IsRequired();
        builder.Property(p => p.PlanCode).HasMaxLength(100).IsRequired();
        builder.Property(p => p.RevisionNumber).IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        // Gate de módulo: default "[]" backfilea filas preexistentes con una lista JSON vacía.
        builder.Property(p => p.EnabledModulesJson).HasColumnType("nvarchar(max)").IsRequired().HasDefaultValue("[]");
        builder.Ignore(p => p.EnabledModules); // computada: se deriva de EnabledModulesJson
        // V2-F5-L03: estado comercial y retención de cobro para el directorio de la consola.
        builder.Property(p => p.SubscriptionStatus).HasMaxLength(40);
        builder.Property(p => p.BillingHeldAtUtc);

        builder.HasIndex(p => p.TenantId).IsUnique();
    }
}
