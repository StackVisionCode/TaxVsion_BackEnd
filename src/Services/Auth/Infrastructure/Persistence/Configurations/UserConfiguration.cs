using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TaxVision.Auth.Domain.Common;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);
        builder.Property(user => user.TenantId).IsRequired();
        builder.Property(user => user.Name).HasMaxLength(100).IsRequired();
        builder.Property(user => user.LastName).HasMaxLength(100).IsRequired();
        builder
            .Property(user => user.Email)
            .HasConversion(email => email.Value, value => EmailAddress.FromTrusted(value))
            .HasMaxLength(320)
            .IsRequired();
        builder.Property(user => user.PasswordHash).HasMaxLength(512).IsRequired();
        builder.Property(user => user.ActorType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(user => user.IsActive).IsRequired();
        builder.Property(user => user.SlotPriorityAt);
        builder.Property(user => user.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(user => user.RemovedAtUtc);
        builder.Property(user => user.DeactivationReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(user => user.CustomerStatusChangedAtUtc);
        builder.Property(user => user.TimeZoneId).HasMaxLength(64);
        builder.Property(user => user.Language).HasMaxLength(5);
        builder.Property(user => user.PhoneNumber).HasMaxLength(20);
        builder.Property(user => user.EmailVerified).IsRequired();
        builder.Property(user => user.PhoneVerified).IsRequired();
        builder.Property(user => user.MfaEnabled).IsRequired();
        // Estado de la credencial (03 §16): Active por defecto para las filas existentes.
        builder.Property(user => user.CredentialStatus).IsRequired();
        builder.Property(user => user.CredentialStateReasonCode);
        builder
            .Property(user => user.CredentialStateReasonNote)
            .HasMaxLength(TaxVision.Auth.Domain.Credentials.CredentialAdministrationReason.MaxNoteLength);
        builder.Property(user => user.CredentialStateChangedAtUtc);
        builder.Property(user => user.EmailChangedByOfficeAtUtc);
        builder.Property(user => user.CredentialStateChangedByUserId);
        builder.Property(user => user.FailedLoginCount).IsRequired();
        builder.Property(user => user.PermissionsVersion).IsRequired();
        builder.Property(user => user.PermissionsBackfilledAt);
        builder.Property(user => user.CreatedAtUtc).IsRequired();
        builder.Property(user => user.OnboardingId);
        // Cuenta de emergencia (SEC-04): todas nulas salvo la marca, que nace en false.
        builder.Property(user => user.IsBreakGlass).IsRequired();
        builder.Property(user => user.BreakGlassActivatedAtUtc);
        builder.Property(user => user.BreakGlassExpiresAtUtc);
        builder.Property(user => user.BreakGlassReviewedAtUtc);
        builder.Property(user => user.BreakGlassReviewedByUserId);
        builder.Property(user => user.BreakGlassReviewOverdueNotifiedAtUtc);
        builder.Property(user => user.RowVersion).IsRowVersion();
        builder.Property(user => user.AvatarFileId);
        builder.Property(user => user.PendingAvatarFileId);
        builder.Property(user => user.PendingAvatarRequestedAtUtc);
        builder.Property(user => user.AvatarModerationFileId);
        builder.Property(user => user.AvatarModerationState).HasConversion<string>().HasMaxLength(16);
        // El mantenimiento barre las fotos pendientes vencidas de todas las oficinas.
        builder
            .HasIndex(user => user.PendingAvatarRequestedAtUtc)
            .HasFilter("[PendingAvatarRequestedAtUtc] IS NOT NULL");
        // Email único por oficina dentro de cada tipo de cuenta: la misma persona puede ser empleado y
        // cliente (cuentas Staff y Portal separadas). El filtro repite UserAccountKinds.Of.
        // D-8: el staff retirado queda fuera del índice — su fila es histórica y la persona puede volver
        // con una cuenta nueva y el mismo email (a lo sumo una cuenta no retirada por email y oficina).
        builder
            .HasIndex(user => new { user.TenantId, user.Email }, "IX_Users_TenantId_Email_Staff")
            .IsUnique()
            .HasFilter("[ActorType] <> N'CustomerPortal' AND [Status] <> N'Offboarded'");
        builder
            .HasIndex(user => new { user.TenantId, user.Email }, "IX_Users_TenantId_Email_Portal")
            .IsUnique()
            .HasFilter("[ActorType] = N'CustomerPortal'");
        builder.HasIndex(user => new { user.TenantId, user.ActorType });
        builder.HasIndex(user => new { user.TenantId, user.CustomerId }).HasFilter("[CustomerId] IS NOT NULL");
        builder.HasIndex(user => user.OnboardingId).IsUnique().HasFilter("[OnboardingId] IS NOT NULL");
        builder.Ignore(user => user.Roles);
        builder.Ignore(user => user.AccountKind);
        builder.Ignore(user => user.IsOwner);
        builder.Ignore(user => user.HasLoginFailures);
        builder.Ignore(user => user.CredentialState);

        var converter = new ValueConverter<List<string>, string>(
            roles => JsonSerializer.Serialize(roles, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null) ?? new List<string>()
        );

        var comparer = new ValueComparer<List<string>>(
            (left, right) => left != null && right != null && left.SequenceEqual(right),
            roles => roles.Aggregate(0, (hash, role) => HashCode.Combine(hash, role.GetHashCode())),
            roles => roles.ToList()
        );

        var rolesProperty = builder
            .Property<List<string>>("_roles")
            .HasColumnName("Roles")
            .HasColumnType("nvarchar(max)")
            .HasConversion(converter);

        rolesProperty.Metadata.SetValueComparer(comparer);
    }
}
