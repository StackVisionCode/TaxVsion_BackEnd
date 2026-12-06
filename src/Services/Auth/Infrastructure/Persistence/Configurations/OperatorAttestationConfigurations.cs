using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

public sealed class OperatorNoticeVersionConfiguration : IEntityTypeConfiguration<OperatorNoticeVersion>
{
    public void Configure(EntityTypeBuilder<OperatorNoticeVersion> builder)
    {
        builder.ToTable("OperatorNoticeVersions");
        builder.HasKey(notice => notice.Id);
        builder.Ignore(notice => notice.DomainEvents);

        builder.Property(notice => notice.Text).HasMaxLength(OperatorNoticeVersion.MaxTextLength).IsRequired();
        builder.Property(notice => notice.ContentHash).HasMaxLength(64).IsRequired();
        builder.Property(notice => notice.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(notice => notice.PublishReason).HasMaxLength(500);

        // Un número por versión publicada: dos publicaciones a la vez chocan aquí.
        builder
            .HasIndex(notice => new { notice.TenantId, notice.Version })
            .IsUnique()
            .HasFilter("[Version] IS NOT NULL");
    }
}

public sealed class OperatorAttestationConfiguration : IEntityTypeConfiguration<OperatorAttestation>
{
    public void Configure(EntityTypeBuilder<OperatorAttestation> builder)
    {
        builder.ToTable("OperatorAttestations");
        builder.HasKey(attestation => attestation.Id);

        builder.Property(attestation => attestation.ContentHash).HasMaxLength(64).IsRequired();
        builder
            .Property(attestation => attestation.TypedFullName)
            .HasMaxLength(OperatorAttestation.MaxNameLength)
            .IsRequired();
        builder.Property(attestation => attestation.IpMasked).HasMaxLength(64);
        builder.Property(attestation => attestation.LocationCorrectionReason).HasMaxLength(500);

        // Una firma por operador y versión.
        builder.HasIndex(attestation => new { attestation.UserId, attestation.NoticeVersionId }).IsUnique();
        builder
            .HasOne<OperatorNoticeVersion>()
            .WithMany()
            .HasForeignKey(attestation => attestation.NoticeVersionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
