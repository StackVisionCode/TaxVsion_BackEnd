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
        builder.Property(u => u.Token).HasMaxLength(EmailUnsubscribe.MaxTokenLength).IsRequired();
        builder.Property(u => u.CreatedAtUtc).IsRequired();
        builder.Property(u => u.Source).HasConversion<int?>();
        builder.Ignore(u => u.IsUnsubscribed);

        // Una fila por correo y oficina; el token se busca sin oficina (endpoint público).
        builder.HasIndex(u => new { u.TenantId, u.Email }).IsUnique();
        builder.HasIndex(u => u.Token).IsUnique();
    }
}
