using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// Backfill de arranque: recomputa el set de permisos de cada rol de sistema existente
/// (Tenant Admin / Employee / Customer Portal, en cada tenant) contra el catálogo actual.
/// <para>
/// <see cref="TaxVision.Auth.Infrastructure.Persistence.Repositories.RoleRepository.EnsureSystemRolesAsync"/>
/// solo computa <see cref="PermissionCatalog.SystemRoleDefaults"/> UNA VEZ, al crear el tenant — un
/// permiso agregado al catálogo después de eso nunca llega a las filas RolePermission de tenants
/// ya existentes. Antes de esta sesión eso era inofensivo porque TenantAdmin pasaba HasPermission
/// por bypass de rol sin importar el claim real; al retirar ese bypass (auditoría de permisos
/// PlatformAdmin-only vs TenantAdmin) quedó expuesto: un TenantAdmin real recibió 403 en
/// Postmaster/ProvidersController pese a que el catálogo sí incluía postmaster.providers.read por
/// defecto — sus RolePermission nunca se habían actualizado desde que el tenant se creó.
/// </para>
/// Seguro por diseño: <see cref="Role.SetPermissions"/> solo permite reemplazar el set completo de
/// un rol de sistema vía <c>seeding: true</c> — los roles de sistema son inmutables fuera de este
/// mecanismo (<see cref="Role.Update"/>/<see cref="Role.Deactivate"/> los rechazan explícitamente),
/// así que no hay ninguna customización manual del tenant que este resync pueda pisar.
/// Idempotente: EF solo genera UPDATE/INSERT/DELETE para las filas que realmente cambiaron.
/// <para>
/// RBAC Fase 2 (RBAC_Hardening_Plan.md): el plan original pedía un <c>TenantAdminPermissionsBackfillService</c>
/// nuevo con su propia tabla de cursor. Se descartó a propósito — este servicio ya cubre exactamente
/// ese caso (incluye <c>SystemTenantAdmin</c>, corre en cada arranque, es idempotente por diseño) y
/// duplicar la lógica habría violado la Regla de oro #1 del plan ("cero rediseño"). Lo único que le
/// faltaba era publicar <see cref="RolePermissionsChangedIntegrationEvent"/> por cada rol
/// efectivamente modificado — gap ya documentado en <c>project_fase3_permissions_backfill.md</c>
/// ("SystemRolePermissionsSyncService bumps Role.PermissionsVersion without publishing the new
/// event") — así que se cierra acá en vez de en un servicio paralelo.
/// </para>
/// </summary>
public sealed class SystemRolePermissionsSyncService(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<SystemRolePermissionsSyncService> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        // Lectura sin cambios: qué roles de sistema difieren del catálogo.
        List<Guid> outdatedRoleIds;
        int totalSystemRoles;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

            // RBAC Fase 5 — resync cross-tenant deliberado (recomputa el rol de sistema de CADA
            // tenant contra el catálogo actual), no un olvido de filtrar por tenant.
            var systemRoles = await db
                .Roles.IgnoreQueryFilters()
                .AsNoTracking()
                .Include(role => role.Permissions)
                .Where(role => role.IsSystem || role.TenantId == PlatformTenant.Id)
                .ToListAsync(cancellationToken);

            totalSystemRoles = systemRoles.Count;
            outdatedRoleIds = systemRoles.Where(IsOutdated).Select(role => role.Id).ToList();
        }

        if (outdatedRoleIds.Count == 0)
            return;

        // Una unidad por rol: el rol, la versión de sus titulares y sus avisos se confirman juntos.
        var summary = await TransactionalJobUnit.RunEachAsync<Guid, AuthDbContext>(
            scopeFactory,
            outdatedRoleIds,
            ResyncRoleAsync,
            logger,
            cancellationToken
        );

        logger.LogInformation(
            "SystemRolePermissionsSync: resynced {Updated} of {Total} system role(s) against the current PermissionCatalog ({Failed} failed).",
            summary.Committed,
            totalSystemRoles,
            summary.Failed + summary.Conflicts
        );
    }

    private static async Task<bool> ResyncRoleAsync(
        Guid roleId,
        JobUnitContext<AuthDbContext> unit,
        CancellationToken ct
    )
    {
        var role = await unit
            .DbContext.Roles.IgnoreQueryFilters()
            .Include(r => r.Permissions)
            .SingleOrDefaultAsync(r => r.Id == roleId, ct);
        if (role is null || !IsOutdated(role))
            return false;

        role.SetPermissions(ExpectedIds(role), seeding: role.IsSystem);
        // El fan-out lee los titulares y sus roles de la base: el rol tiene que estar guardado (misma transacción).
        await unit.DbContext.SaveChangesAsync(ct);

        var users = unit.Services.GetRequiredService<IUserRepository>();
        var roles = unit.Services.GetRequiredService<IRoleRepository>();
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        var codeById = PermissionCatalog.All.ToDictionary(definition => definition.Id, definition => definition.Code);
        var permissionCodes = role
            .Permissions.Select(link => link.PermissionId)
            .Where(codeById.ContainsKey)
            .Select(id => codeById[id])
            .ToArray();
        var correlationId = Guid.NewGuid().ToString("N");

        await unit.PublishAsync(
            new RolePermissionsChangedIntegrationEvent
            {
                TenantId = role.TenantId,
                RoleId = role.Id,
                RoleName = role.Name,
                PermissionCodes = permissionCodes,
                PermissionsVersion = role.PermissionsVersion,
                CorrelationId = correlationId,
            }
        );

        // Y por titular, con sus códigos efectivos: los denies por usuario viven solo en
        // Auth, así que ninguna proyección puede resolverlos por su cuenta. El fan-out sube
        // PermissionsVersion de cada titular; la unidad lo guarda al confirmar.
        await RolePermissionsFanOut.PublishForRoleHoldersAsync(
            role.TenantId,
            role.Id,
            catalog,
            users,
            roles,
            unit.Outbox,
            correlationId,
            ct
        );
        return true;
    }

    private static bool IsOutdated(Role role) =>
        !role.Permissions.Select(link => link.PermissionId).ToHashSet().SetEquals(ExpectedIds(role));

    private static List<Guid> ExpectedIds(Role role) => role.IsSystem ? SystemIds(role) : OperatorRoleIds(role);

    // Un rol de operador conserva lo que tenga; solo se ajustan los permisos fijos del Administrator.
    private static List<Guid> OperatorRoleIds(Role role)
    {
        var current = role.Permissions.Select(link => link.PermissionId);
        var administratorOnly = PermissionCatalog.AdministratorOnlyCodes.Select(PermissionCatalog.IdOf);
        return role.TemplateCode == PlatformRoleTemplates.PlatformAdministrator.Code
            ? current.Union(administratorOnly).ToList()
            : current.Except(administratorOnly).ToList();
    }

    // 2026-08-06: TenantAdmin usa el set que SÍ incluye IsDangerous (ver doc-comment de
    // PermissionCatalog.SystemTenantAdminRootPermissions) — este resync es también el
    // mecanismo que cierra el gap retroactivamente para TODOS los tenants ya existentes,
    // no solo los que se creen de acá en adelante.
    private static List<Guid> SystemIds(Role role) =>
        (
            role.Name == Role.SystemTenantAdmin
                ? PermissionCatalog.SystemTenantAdminRootPermissions()
                : PermissionCatalog.SystemRoleDefaults(role.Name)
        )
            .Select(PermissionCatalog.IdOf)
            .ToList();
}
