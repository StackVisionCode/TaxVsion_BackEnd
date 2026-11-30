using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Infrastructure.Persistence.Configurations;

/// <summary>Historial de la política de la cuota: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class SignatureQuotaPolicyChangeConfiguration : IEntityTypeConfiguration<SignatureQuotaPolicyChange>
{
    public void Configure(EntityTypeBuilder<SignatureQuotaPolicyChange> builder)
    {
        builder.ToTable("SignatureQuotaPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(SignatureQuotaPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_SignatureQuotaPolicyChanges_AtUtc");
    }
}
