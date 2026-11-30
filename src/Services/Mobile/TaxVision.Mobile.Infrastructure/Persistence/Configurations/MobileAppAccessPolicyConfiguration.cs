using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Interruptor del acceso a la app: una fila sin oficina y su historial de cambios.</summary>
public sealed class MobileAppAccessPolicyConfiguration : IEntityTypeConfiguration<MobileAppAccessPolicy>
{
    public void Configure(EntityTypeBuilder<MobileAppAccessPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);

        builder.ToTable("MobileAppAccessPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Mode).HasConversion<int>().IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(MobileAppAccessPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
