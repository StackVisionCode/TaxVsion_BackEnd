using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Infrastructure.Persistence.Configurations;

/// <summary>V2-F5-L10: saga de purga, una corrida por oficina con un paso por servicio.</summary>
public sealed class TenantPurgeRunConfiguration : IEntityTypeConfiguration<TenantPurgeRun>
{
    public void Configure(EntityTypeBuilder<TenantPurgeRun> b)
    {
        b.ToTable("TenantPurgeRuns");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedNever();
        b.HasIndex(r => r.TenantId).IsUnique();
        b.HasIndex(r => new { r.StalledAtUtc, r.LastRequestedAtUtc });
        b.Ignore(r => r.AllCompleted);
        b.Ignore(r => r.Status);
        b.Ignore(r => r.CompletedAtUtc);
        b.Ignore(r => r.PendingServices);

        b.HasMany(r => r.Steps).WithOne().HasForeignKey(s => s.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(r => r.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class TenantPurgeRunStepConfiguration : IEntityTypeConfiguration<TenantPurgeRunStep>
{
    public void Configure(EntityTypeBuilder<TenantPurgeRunStep> b)
    {
        b.ToTable("TenantPurgeRunSteps");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();
        b.Property(s => s.Service).HasMaxLength(TenantPurgeRunStep.ServiceMaxLength).IsRequired();
        b.Property(s => s.RetainedLegalExceptions).HasMaxLength(TenantPurgeRunStep.RetainedMaxLength);
        b.Ignore(s => s.IsCompleted);
        b.HasIndex(s => new { s.RunId, s.Service }).IsUnique();
    }
}
