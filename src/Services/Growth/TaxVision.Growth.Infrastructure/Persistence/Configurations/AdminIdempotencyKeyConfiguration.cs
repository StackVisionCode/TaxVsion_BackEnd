using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Growth.Infrastructure.Persistence.Idempotency;

namespace TaxVision.Growth.Infrastructure.Persistence.Configurations;

public sealed class AdminIdempotencyKeyConfiguration : IEntityTypeConfiguration<AdminIdempotencyKey>
{
    public void Configure(EntityTypeBuilder<AdminIdempotencyKey> builder)
    {
        builder.ToTable("AdminIdempotencyKeys", GrowthSchemas.Integration);
        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedNever();
        builder.Property(k => k.Key).HasMaxLength(AdminIdempotencyKey.MaxKeyLength).IsRequired();
        builder.Property(k => k.Route).HasMaxLength(AdminIdempotencyKey.MaxRouteLength).IsRequired();
        builder.Property(k => k.BodyHash).HasColumnType("char(64)").IsFixedLength().IsRequired();
        builder.Property(k => k.ResponseJson).HasColumnType("nvarchar(max)");
        builder.Ignore(k => k.IsCompleted);

        // Única por operador y clave.
        builder
            .HasIndex(k => new { k.OperatorUserId, k.Key })
            .IsUnique()
            .HasDatabaseName("UX_AdminIdempotencyKeys_Operator_Key");
        builder.HasIndex(k => k.ExpiresAtUtc).HasDatabaseName("IX_AdminIdempotencyKeys_ExpiresAtUtc");
    }
}
