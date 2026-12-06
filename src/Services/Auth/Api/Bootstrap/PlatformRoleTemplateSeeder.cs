using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Jobs;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// V2-F1-L08: siembra en la oficina de plataforma las plantillas de operador que falten, una por transacción.
/// Solo crea: una plantilla ya sembrada es un rol editable y no se resincroniza. Si ya hay un rol con el mismo
/// nombre sin plantilla, se deja como está y se avisa.
/// </summary>
public sealed class PlatformRoleTemplateSeeder(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<PlatformRoleTemplateSeeder> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var summary = await TransactionalJobUnit.RunEachAsync<PlatformRoleTemplate, AuthDbContext>(
            scopeFactory,
            PlatformRoleTemplates.All,
            SeedAsync,
            logger,
            cancellationToken
        );

        if (summary.Committed > 0 || summary.Failed + summary.Conflicts > 0)
            logger.LogInformation(
                "PlatformRoleTemplateSeeder: created {Created} operator role template(s) ({Failed} failed).",
                summary.Committed,
                summary.Failed + summary.Conflicts
            );
    }

    private async Task<bool> SeedAsync(
        PlatformRoleTemplate template,
        JobUnitContext<AuthDbContext> unit,
        CancellationToken ct
    )
    {
        var platformRoles = unit.DbContext.Roles.IgnoreQueryFilters().Where(role => role.TenantId == PlatformTenant.Id);
        if (await platformRoles.AnyAsync(role => role.TemplateCode == template.Code, ct))
            return false;

        if (await platformRoles.AnyAsync(role => role.Name == template.Name, ct))
        {
            logger.LogWarning(
                "PlatformRoleTemplateSeeder: a platform role named {RoleName} already exists without template {TemplateCode}; left untouched.",
                template.Name,
                template.Code
            );
            return false;
        }

        var catalog = await unit.DbContext.Permissions.AsNoTracking().ToListAsync(ct);
        var permissionIds = template.PermissionCodes.Select(PermissionCatalog.IdOf).ToList();
        var ceiling = PermissionCeiling.Validate(catalog, permissionIds, new HashSet<string>(), PlatformTenant.Id);
        if (ceiling.IsFailure)
        {
            logger.LogError(
                "PlatformRoleTemplateSeeder: template {TemplateCode} exceeds the platform ceiling: {Reason}",
                template.Code,
                ceiling.Error.Message
            );
            return false;
        }

        var created = Role.CreateFromTemplate(PlatformTenant.Id, template);
        if (created.IsFailure)
        {
            logger.LogError(
                "PlatformRoleTemplateSeeder: template {TemplateCode} is invalid: {Reason}",
                template.Code,
                created.Error.Message
            );
            return false;
        }

        // Rol nuevo sin titulares: no hace falta aviso de permisos.
        created.Value.SetPermissions(permissionIds);
        unit.DbContext.Roles.Add(created.Value);
        return true;
    }
}
