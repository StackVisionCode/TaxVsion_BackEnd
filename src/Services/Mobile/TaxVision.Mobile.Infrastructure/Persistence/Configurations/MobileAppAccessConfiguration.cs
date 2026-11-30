using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Derecho de cada oficina a la app del cliente: una fila por oficina.</summary>
public sealed class MobileAppAccessConfiguration : IEntityTypeConfiguration<MobileAppAccess>
{
    public void Configure(EntityTypeBuilder<MobileAppAccess> builder)
    {
        builder.ToTable("MobileAppAccess");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.ClientMobileAccess);
        builder.Property(a => a.LostAtUtc);
        builder.Property(a => a.RevisionNumber).IsRequired();
        builder.Property(a => a.UpdatedAtUtc).IsRequired();

        builder.HasIndex(a => a.TenantId).IsUnique();
    }
}
