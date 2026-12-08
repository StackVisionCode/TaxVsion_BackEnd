using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Regla de kilometraje de la plataforma: una fila sin oficina y su historial.</summary>
public sealed class MileagePolicyConfiguration : IEntityTypeConfiguration<MileagePolicy>
{
    public void Configure(EntityTypeBuilder<MileagePolicy> b)
    {
        b.ToTable("MobileMileagePolicies");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Version).IsRowVersion();
        b.HasMany(x => x.Changes).WithOne().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Cascade);
        b.Metadata.FindNavigation(nameof(MileagePolicy.Changes))!.SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class MileagePolicyChangeConfiguration : IEntityTypeConfiguration<MileagePolicyChange>
{
    public void Configure(EntityTypeBuilder<MileagePolicyChange> b)
    {
        b.ToTable("MobileMileagePolicyChanges");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Reason).HasMaxLength(MileagePolicy.MaxReasonLength);
        b.HasIndex(x => x.AtUtc);
    }
}
