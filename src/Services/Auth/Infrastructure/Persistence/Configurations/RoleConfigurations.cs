using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo EF Core de Permission: tabla, índice único por código y sembrado del catálogo global de permisos.</summary>
public sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> builder)
    {
        builder.ToTable("Permissions");
        builder.HasKey(permission => permission.Id);
        builder.Property(permission => permission.Code).HasMaxLength(64).IsRequired();
        builder.Property(permission => permission.Module).HasMaxLength(32).IsRequired();
        builder.Property(permission => permission.Description).HasMaxLength(256).IsRequired();
        builder.Property(permission => permission.IsAssignableByTenant).IsRequired();
        builder.Property(permission => permission.PlatformOnly).IsRequired();
        builder.Property(permission => permission.IsDangerous).IsRequired();
        builder.Property(permission => permission.IsReserved).IsRequired();
        builder.Property(permission => permission.GatedModule).HasMaxLength(32);
        builder.HasIndex(permission => permission.Code).IsUnique();

        // Mismo patrón que AddOnDefinitionConfiguration (Subscription) para List<BillingCycle>:
        // CSV en una sola columna + ValueComparer explícito para que EF detecte cambios por valor,
        // no por referencia (el array es reasignado completo, nunca mutado in-place).
        var allowedActorTypesConverter = new ValueConverter<IReadOnlyList<UserActorType>, string>(
            actorTypes => string.Join(',', actorTypes),
            csv => ParseAllowedActorTypes(csv)
        );
        var allowedActorTypesComparer = new ValueComparer<IReadOnlyList<UserActorType>>(
            (a, b) => (a ?? Array.Empty<UserActorType>()).SequenceEqual(b ?? Array.Empty<UserActorType>()),
            actorTypes => actorTypes.Aggregate(0, (hash, actorType) => HashCode.Combine(hash, actorType)),
            actorTypes => actorTypes.ToArray()
        );
        builder
            .Property(permission => permission.AllowedActorTypes)
            .HasConversion(allowedActorTypesConverter)
            .HasMaxLength(100)
            .IsRequired()
            .Metadata.SetValueComparer(allowedActorTypesComparer);

        // Sembrado del catálogo global (GUID fijos definidos en PermissionCatalog). AllowedActorTypes
        // siempre se resuelve a un valor concreto acá (nunca null en la fila) — ver
        // Permission.InferAllowedActorTypes para el criterio de default cuando el catálogo no lo
        // declara explícito.
        builder.HasData(
            PermissionCatalog.All.Select(definition => new
            {
                definition.Id,
                definition.Code,
                definition.Module,
                definition.Description,
                definition.IsCustomerPortal,
                definition.IsAssignableByTenant,
                definition.PlatformOnly,
                AllowedActorTypes = definition.AllowedActorTypes
                    ?? Permission.InferAllowedActorTypes(definition.IsCustomerPortal, definition.PlatformOnly),
                definition.IsDangerous,
                definition.IsReserved,
                definition.GatedModule,
            })
        );
    }

    private static UserActorType[] ParseAllowedActorTypes(string csv) =>
        string.IsNullOrEmpty(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<UserActorType>).ToArray();
}

/// <summary>Mapeo EF Core de Role: tabla, índice único por tenant/nombre y relación con sus permisos (acceso por campo).</summary>
public sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("Roles");
        builder.HasKey(role => role.Id);
        builder.Property(role => role.TenantId).IsRequired();
        builder.Property(role => role.Name).HasMaxLength(60).IsRequired();
        builder.Property(role => role.Description).HasMaxLength(256);
        builder.Property(role => role.IsSystem).IsRequired();
        builder.Property(role => role.IsActive).IsRequired();
        builder.Property(role => role.CreatedAtUtc).IsRequired();
        builder.Property(role => role.PermissionsVersion).IsRequired();
        builder.Property(role => role.RowVersion).IsRowVersion();

        // Como string y nullable: mismo criterio que User.ActorType (ver el doc-comment de
        // UserActorType sobre no transportar el ordinal). null = rol sin destino declarado.
        builder.Property(role => role.TargetActorType).HasConversion<string>().HasMaxLength(32);

        builder.HasIndex(role => new { role.TenantId, role.Name }).IsUnique();

        // Una plantilla de operador se siembra una sola vez por oficina.
        builder.Property(role => role.TemplateCode).HasMaxLength(64);
        builder
            .HasIndex(role => new { role.TenantId, role.TemplateCode })
            .IsUnique()
            .HasFilter("[TemplateCode] IS NOT NULL");

        builder
            .HasMany(role => role.Permissions)
            .WithOne()
            .HasForeignKey(link => link.RoleId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(role => role.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Mapeo EF Core de RolePermission: tabla de enlace rol-permiso con clave compuesta y relación en cascada con el permiso.</summary>
public sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("RolePermissions");
        builder.HasKey(link => new { link.RoleId, link.PermissionId });

        builder
            .HasOne<Permission>()
            .WithMany()
            .HasForeignKey(link => link.PermissionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Mapeo EF Core de UserRole: tabla de enlace usuario-rol con clave compuesta y relaciones en cascada con usuario y rol.</summary>
public sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> builder)
    {
        builder.ToTable("UserRoles");
        builder.HasKey(link => new { link.UserId, link.RoleId });
        builder.Property(link => link.AssignedAtUtc).IsRequired();

        builder.HasIndex(link => link.RoleId);

        builder.HasOne<User>().WithMany().HasForeignKey(link => link.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Role>().WithMany().HasForeignKey(link => link.RoleId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>EF Core mapping for UserPermissionDeny: the per-user permission denial link, with a composite
/// key (UserId, PermissionId) and cascade relations to the user and the permission. Mirrors
/// <see cref="UserRoleConfiguration"/>.</summary>
public sealed class UserPermissionDenyConfiguration : IEntityTypeConfiguration<UserPermissionDeny>
{
    public void Configure(EntityTypeBuilder<UserPermissionDeny> builder)
    {
        builder.ToTable("UserPermissionDenies");
        builder.HasKey(link => new { link.UserId, link.PermissionId });
        builder.Property(link => link.DeniedAtUtc).IsRequired();
        builder.Property(link => link.Reason).HasMaxLength(UserPermissionDeny.ReasonMaxLength);

        builder.HasIndex(link => link.PermissionId);

        // El job de expiración barre por fecha: sin este índice hace un scan de toda la tabla.
        builder.HasIndex(link => link.ExpiresAtUtc);

        builder.HasOne<User>().WithMany().HasForeignKey(link => link.UserId).OnDelete(DeleteBehavior.Cascade);

        builder
            .HasOne<Permission>()
            .WithMany()
            .HasForeignKey(link => link.PermissionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
