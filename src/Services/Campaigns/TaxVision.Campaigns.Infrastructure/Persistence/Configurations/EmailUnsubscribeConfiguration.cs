using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

public sealed class EmailUnsubscribeConfiguration : IEntityTypeConfiguration<EmailUnsubscribe>
{
    public void Configure(EntityTypeBuilder<EmailUnsubscribe> builder)
    {
        builder.ToTable("EmailUnsubscribes");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.TenantId).IsRequired();
        builder.Property(u => u.Email).HasMaxLength(320).IsRequired();
        builder.Property(u => u.CreatedAtUtc).IsRequired();
        builder.Property(u => u.Source).HasConversion<int?>();
        builder.Ignore(u => u.IsUnsubscribed);

        // Una fila por correo y oficina; el token se busca sin oficina (endpoint público).
        builder.HasIndex(u => new { u.TenantId, u.Email }).IsUnique();
        builder
            .HasMany(u => u.Tokens)
            .WithOne()
            .HasForeignKey(t => t.EmailUnsubscribeId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(u => u.Tokens).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>CA-23: hash de cada token de baja enviado; el token en claro no se guarda.</summary>
public sealed class EmailUnsubscribeTokenConfiguration : IEntityTypeConfiguration<EmailUnsubscribeToken>
{
    public void Configure(EntityTypeBuilder<EmailUnsubscribeToken> builder)
    {
        builder.ToTable("EmailUnsubscribeTokens");
        builder.HasKey(t => t.Id);
        // El id lo pone el dominio: la fila nueva entra como Added aunque llegue por la colección.
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.TenantId).IsRequired();
        builder.Property(t => t.TokenHash).HasMaxLength(EmailUnsubscribeToken.HashLength).IsRequired();
        builder.Property(t => t.IssuedAtUtc).IsRequired();
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => t.TenantId);
    }
}
