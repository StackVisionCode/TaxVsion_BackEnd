using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Admin;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class AdminIdempotencyKeyConfiguration : IEntityTypeConfiguration<AdminIdempotencyKey>
{
    public void Configure(EntityTypeBuilder<AdminIdempotencyKey> builder)
    {
        builder.ToTable("AdminIdempotencyKeys");
        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedNever();
        builder.Property(k => k.OperatorUserId).IsRequired();
        builder.Property(k => k.Route).HasMaxLength(AdminIdempotencyKey.RouteMaxLength).IsRequired();
        builder.Property(k => k.Key).HasMaxLength(AdminIdempotencyKey.KeyMaxLength).IsRequired();
        builder
            .Property(k => k.BodyHash)
            .HasMaxLength(AdminIdempotencyKey.BodyHashLength)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(k => k.ResponseBody);
        builder.Property(k => k.CreatedAtUtc).IsRequired();
        builder.Property(k => k.ExpiresAtUtc).IsRequired();
        builder.Ignore(k => k.IsCompleted);

        // Una clave por operador y ruta; dos intentos simultáneos los resuelve este índice.
        builder
            .HasIndex(k => new
            {
                k.OperatorUserId,
                k.Route,
                k.Key,
            })
            .IsUnique();
    }
}
