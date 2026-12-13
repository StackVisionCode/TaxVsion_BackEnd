using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Connectors.Domain.Providers;

namespace TaxVision.Connectors.Infrastructure.Persistence.Configurations;

public sealed class MailProviderAppConfiguration : IEntityTypeConfiguration<MailProviderApp>
{
    public void Configure(EntityTypeBuilder<MailProviderApp> builder)
    {
        builder.ToTable("MailProviderApps");
        builder.HasKey(app => app.Id);
        builder.Property(app => app.Provider).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(app => app.ClientId).HasMaxLength(200).IsRequired();
        builder.Property(app => app.SecretHint).HasMaxLength(4).IsRequired();
        builder.Property(app => app.DirectoryId).HasMaxLength(253);
        builder.Property(app => app.PushTopic).HasMaxLength(500);
        builder.Property(app => app.PushAudience).HasMaxLength(500);
        builder.Property(app => app.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(app => app.RowVersion).IsRowVersion();

        builder.HasIndex(app => new { app.Provider, app.ClientId }).IsUnique();
        // Una sola vigente por proveedor. Status va en el índice para que EF guarde antes la que se retira.
        builder
            .HasIndex(app => new { app.Provider, app.Status })
            .IsUnique()
            .HasFilter("[Status] = 'Current'")
            .HasDatabaseName("UX_MailProviderApps_Current");

        builder.OwnsOne(
            app => app.ClientSecret,
            secret =>
            {
                secret.Property(s => s.Ciphertext).HasColumnName("ClientSecretCiphertext").IsRequired();
                secret.Property(s => s.Nonce).HasColumnName("ClientSecretNonce").IsRequired();
                secret.Property(s => s.Tag).HasColumnName("ClientSecretTag").IsRequired();
                secret.Property(s => s.KeyVersion).HasColumnName("ClientSecretKeyVersion").IsRequired();
            }
        );
        builder.Navigation(app => app.ClientSecret).IsRequired();

        builder.OwnsOne(
            app => app.NotificationSecret,
            secret =>
            {
                secret.Property(s => s.Ciphertext).HasColumnName("NotificationSecretCiphertext");
                secret.Property(s => s.Nonce).HasColumnName("NotificationSecretNonce");
                secret.Property(s => s.Tag).HasColumnName("NotificationSecretTag");
                secret.Property(s => s.KeyVersion).HasColumnName("NotificationSecretKeyVersion");
            }
        );
    }
}
