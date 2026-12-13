using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>SP-37: una sola fila (<c>Id = "global"</c>) con los umbrales de las alertas de seguridad.</summary>
public sealed class SecurityAlertPolicyConfiguration : IEntityTypeConfiguration<SecurityAlertPolicy>
{
    public void Configure(EntityTypeBuilder<SecurityAlertPolicy> builder)
    {
        builder.ToTable("SecurityAlertPolicies");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.Id).HasMaxLength(16).ValueGeneratedNever();
        builder.Property(policy => policy.UpdatedAtUtc).IsRequired();
        builder.Property(policy => policy.UpdatedBy).IsRequired();
        builder.Property(policy => policy.Version).IsRowVersion();
        builder.Ignore(policy => policy.FailedLoginWindow);
        builder.Ignore(policy => policy.AccessDeniedWindow);
        builder.Ignore(policy => policy.Thresholds);
    }
}

/// <summary>SP-37: alertas registradas. La clave única evita avisar dos veces lo mismo, aun con varias réplicas.</summary>
public sealed class PlatformSecurityAlertConfiguration : IEntityTypeConfiguration<PlatformSecurityAlert>
{
    public void Configure(EntityTypeBuilder<PlatformSecurityAlert> builder)
    {
        builder.ToTable("PlatformSecurityAlerts");
        builder.HasKey(alert => alert.Id);
        builder.Property(alert => alert.Id).ValueGeneratedNever();
        builder.Property(alert => alert.Kind).HasMaxLength(48).IsRequired();
        builder.Property(alert => alert.SubjectIp).HasMaxLength(45);
        builder.Property(alert => alert.SubjectKey).HasMaxLength(64).IsRequired();
        builder.Property(alert => alert.Detail).HasMaxLength(PlatformSecurityAlert.MaxDetailLength);
        builder.Property(alert => alert.DedupeKey).HasMaxLength(160).IsRequired();
        builder.Property(alert => alert.DetectedAtUtc).IsRequired();

        builder.HasIndex(alert => alert.DedupeKey).IsUnique();
        builder.HasIndex(alert => new
        {
            alert.Kind,
            alert.SubjectKey,
            alert.DetectedAtUtc,
        });
        builder.HasIndex(alert => alert.DetectedAtUtc);
    }
}
