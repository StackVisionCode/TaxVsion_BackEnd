using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Interruptor del acceso por aplicación: una fila sin oficina y su historial de cambios.</summary>
public sealed class PlatformApplicationAccessPolicyConfiguration
    : IEntityTypeConfiguration<PlatformApplicationAccessPolicy>
{
    public void Configure(EntityTypeBuilder<PlatformApplicationAccessPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);

        builder.ToTable("PlatformApplicationAccessPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Mode).HasConversion<int>().IsRequired();
        // Inv. 08 F4: la migración rellena las filas existentes con Enforce (D2).
        builder.Property(p => p.PortalAccountLimitMode).HasConversion<int>().IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(PlatformApplicationAccessPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
