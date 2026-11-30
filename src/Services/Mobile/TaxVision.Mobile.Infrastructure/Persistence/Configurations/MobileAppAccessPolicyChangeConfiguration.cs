using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Historial de la política de acceso a la app: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class MobileAppAccessPolicyChangeConfiguration : IEntityTypeConfiguration<MobileAppAccessPolicyChange>
{
    public void Configure(EntityTypeBuilder<MobileAppAccessPolicyChange> builder)
    {
        builder.ToTable("MobileAppAccessPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(MobileAppAccessPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_MobileAppAccessPolicyChanges_AtUtc");
    }
}
