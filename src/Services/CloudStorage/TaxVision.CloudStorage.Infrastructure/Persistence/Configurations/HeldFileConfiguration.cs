using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

public sealed class HeldFileConfiguration : IEntityTypeConfiguration<HeldFile>
{
    public void Configure(EntityTypeBuilder<HeldFile> builder)
    {
        builder.ToTable("HeldFiles");
        builder.HasKey(held => held.Id);
        builder.Property(held => held.Id).ValueGeneratedNever();
        builder.Property(held => held.RequestingService).HasMaxLength(64).IsRequired();
        builder.Property(held => held.OwnerType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(held => held.FolderType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(held => held.OriginalName).HasMaxLength(255).IsRequired();
        builder.Property(held => held.ContentType).HasMaxLength(255).IsRequired();
        builder.Property(held => held.ObjectKey).HasMaxLength(200).IsRequired();
        builder.Property(held => held.RequestJson).IsRequired();
        builder.Property(held => held.Reason).HasMaxLength(100).IsRequired();
        builder.HasIndex(held => new { held.Priority, held.HeldAtUtc });
        builder.HasIndex(held => new { held.TenantId, held.FolderType }).IncludeProperties(held => held.SizeBytes);
    }
}
