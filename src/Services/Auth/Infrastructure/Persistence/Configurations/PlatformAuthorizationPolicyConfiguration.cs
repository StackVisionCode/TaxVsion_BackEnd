using BuildingBlocks.Platform.OperatorAudit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Modo de autorización de plataforma: una fila sin oficina, con su historial.</summary>
public sealed class PlatformAuthorizationPolicyConfiguration : IEntityTypeConfiguration<PlatformAuthorizationPolicy>
{
    public void Configure(EntityTypeBuilder<PlatformAuthorizationPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.ServiceModes);

        builder.ToTable("PlatformAuthorizationPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.GlobalMode).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(p => p.ServiceModesJson).IsRequired();
        // La versión también es el token de concurrencia: dos cambios a la vez no pisan la misma versión.
        builder.Property(p => p.Version).IsConcurrencyToken().IsRequired();
        builder.Property(p => p.ChangedByUserId).IsRequired();
        builder.Property(p => p.Reason).HasMaxLength(PlatformReason.MaxLength).IsRequired();
        builder.Property(p => p.ChangedAtUtc).IsRequired();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(PlatformAuthorizationPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class PlatformAuthorizationPolicyChangeConfiguration
    : IEntityTypeConfiguration<PlatformAuthorizationPolicyChange>
{
    public void Configure(EntityTypeBuilder<PlatformAuthorizationPolicyChange> builder)
    {
        builder.ToTable("PlatformAuthorizationPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Version).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(4000).IsRequired();
        builder.Property(c => c.After).HasMaxLength(4000).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(PlatformReason.MaxLength).IsRequired();
        builder.Property(c => c.ChangedByUserId).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_PlatformAuthorizationPolicyChanges_AtUtc");
    }
}
