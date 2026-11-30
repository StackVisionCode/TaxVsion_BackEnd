using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Infrastructure.Persistence.Configurations;

/// <summary>Interruptor de la cuota de firmas: una fila sin oficina y su historial de cambios.</summary>
public sealed class SignatureQuotaPolicyConfiguration : IEntityTypeConfiguration<SignatureQuotaPolicy>
{
    public void Configure(EntityTypeBuilder<SignatureQuotaPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);

        builder.ToTable("SignatureQuotaPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Mode).HasConversion<int>().IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(SignatureQuotaPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
