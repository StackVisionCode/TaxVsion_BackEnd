using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Infrastructure.Persistence.Configurations;

/// <summary>PB-07: corridas de "Delete client" y sus acuses.</summary>
public sealed class CustomerErasureConfiguration : IEntityTypeConfiguration<CustomerErasure>
{
    public void Configure(EntityTypeBuilder<CustomerErasure> b)
    {
        b.ToTable("CustomerErasures");
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.TenantId).IsRequired();
        b.Property(e => e.CustomerId).IsRequired();
        b.Property(e => e.RequestedByUserId).IsRequired();
        b.Property(e => e.RequestedAtUtc).IsRequired();
        b.Property(e => e.RowVersion).IsRowVersion();
        b.Ignore(e => e.PendingServices);

        b.HasMany(e => e.Steps).WithOne().HasForeignKey(s => s.ErasureId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(e => e.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasIndex(e => new
        {
            e.TenantId,
            e.CustomerId,
            e.RequestedAtUtc,
        });
    }
}

public sealed class CustomerErasureStepConfiguration : IEntityTypeConfiguration<CustomerErasureStep>
{
    public void Configure(EntityTypeBuilder<CustomerErasureStep> b)
    {
        b.ToTable("CustomerErasureSteps");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();
        b.Property(s => s.TenantId).IsRequired();
        b.Property(s => s.Service).HasMaxLength(64).IsRequired();
        b.Property(s => s.Retained).HasMaxLength(CustomerErasureStep.MaxRetainedLength);
        // Un acuse por servicio y corrida: un acuse repetido no entra dos veces.
        b.HasIndex(s => new { s.ErasureId, s.Service }).IsUnique();
    }
}

/// <summary>PB-07: bandeja de solicitudes de privacidad.</summary>
public sealed class PrivacyRequestConfiguration : IEntityTypeConfiguration<PrivacyRequest>
{
    public void Configure(EntityTypeBuilder<PrivacyRequest> b)
    {
        b.ToTable("PrivacyRequests");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedNever();
        b.Property(r => r.TenantId).IsRequired();
        b.Property(r => r.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        // PB-08: las filas viejas son de clientes.
        b.Property(r => r.Subject)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired()
            .HasDefaultValue(PrivacyRequestSubject.Client)
            .HasSentinel(PrivacyRequestSubject.Client);
        b.Property(r => r.StaffDisplayName).HasMaxLength(PrivacyRequest.MaxStaffNameLength);
        b.Property(r => r.StaffEmail).HasMaxLength(PrivacyRequest.MaxStaffEmailLength);
        b.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(r => r.Details).HasMaxLength(PrivacyRequest.MaxDetailsLength);
        b.Property(r => r.Response).HasMaxLength(PrivacyRequest.MaxResponseLength);
        b.Property(r => r.RowVersion).IsRowVersion();
        b.Ignore(r => r.IsClosed);
        b.HasIndex(r => new
        {
            r.TenantId,
            r.Status,
            r.DueOn,
        });
        b.HasIndex(r => new { r.TenantId, r.CustomerId });
        b.HasIndex(r => new { r.TenantId, r.StaffUserId });
    }
}

/// <summary>PB-14: una constancia por oficina y mes; el índice único evita avisar dos veces.</summary>
public sealed class ArchivedClientReviewConfiguration : IEntityTypeConfiguration<ArchivedClientReview>
{
    public void Configure(EntityTypeBuilder<ArchivedClientReview> b)
    {
        b.ToTable("ArchivedClientReviews");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedNever();
        b.Property(r => r.TenantId).IsRequired();
        b.HasIndex(r => new { r.TenantId, r.Period }).IsUnique();
    }
}

/// <summary>PB-07: reglas de privacidad de la plataforma (una fila, sembrada con los valores por defecto).</summary>
public sealed class PrivacySettingsConfiguration : IEntityTypeConfiguration<PrivacySettings>
{
    public void Configure(EntityTypeBuilder<PrivacySettings> b)
    {
        b.ToTable("PrivacySettings");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();
        b.Property(s => s.RequestDeadlineDays).IsRequired();
        b.Property(s => s.ReturnRetentionYears).IsRequired();
        b.Property(s => s.ArchivedClientReviewYears)
            .IsRequired()
            .HasDefaultValue(PrivacySettings.DefaultArchivedClientReviewYears);
        b.HasData(
            new
            {
                Id = PrivacySettings.SingletonId,
                RequestDeadlineDays = PrivacySettings.DefaultRequestDeadlineDays,
                ReturnRetentionYears = PrivacySettings.DefaultReturnRetentionYears,
                ArchivedClientReviewYears = PrivacySettings.DefaultArchivedClientReviewYears,
            }
        );
    }
}
