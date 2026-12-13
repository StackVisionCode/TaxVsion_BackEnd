using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>V2-F1-L08: las 9 plantillas de operador siguen la matriz §0.5 y caben bajo el techo de plataforma.</summary>
public sealed class PlatformRoleTemplatesTests
{
    // §0.5 cuenta solo los permisos nuevos de v2; platform.branding.manage viene de la tabla de existentes.
    [Fact]
    public void Templates_match_the_v2_matrix()
    {
        var expected = new Dictionary<string, int>
        {
            ["platform_administrator"] = 79,
            ["support"] = 6,
            ["support_supervisor"] = 20,
            ["sales"] = 14,
            ["finance"] = 24,
            ["engineering"] = 13,
            ["security"] = 27,
            ["auditor"] = 11,
            ["demo_host"] = 1,
        };

        var actual = PlatformRoleTemplates.All.ToDictionary(
            template => template.Code,
            template =>
                template
                    .PermissionCodes.Distinct()
                    .Count(code =>
                        code.StartsWith("platform.", StringComparison.Ordinal)
                        && code != TenantBrandingPermissions.Platform
                    )
        );

        Assert.Equal(expected, actual);
        Assert.All(
            PlatformRoleTemplates.All,
            template => Assert.Equal(template.PermissionCodes.Count, template.PermissionCodes.Distinct().Count())
        );
    }

    [Fact]
    public void No_template_has_owner_assign_or_grant_only_permissions()
    {
        foreach (var template in PlatformRoleTemplates.All)
        {
            Assert.DoesNotContain(PlatformPermissions.OperatorsOwnerAssign, template.PermissionCodes);
            Assert.DoesNotContain(template.PermissionCodes, PermissionCatalog.GrantOnlyCodes.Contains);
        }
    }

    // Conexiones de SMS, correo y drives: solo el Owner y el Platform Administrator.
    [Fact]
    public void Only_the_administrator_template_and_the_owner_have_the_connection_permissions()
    {
        foreach (var template in PlatformRoleTemplates.All)
        {
            var held = template.PermissionCodes.Count(PermissionCatalog.AdministratorOnlyCodes.Contains);
            Assert.Equal(
                template.Code == PlatformRoleTemplates.PlatformAdministrator.Code
                    ? PermissionCatalog.AdministratorOnlyCodes.Count
                    : 0,
                held
            );
        }
        Assert.Subset(
            PermissionCatalog.SystemRoleDefaults(Role.SystemPlatformOwner).ToHashSet(),
            PermissionCatalog.AdministratorOnlyCodes.ToHashSet()
        );
    }

    [Fact]
    public void Every_template_passes_the_platform_ceiling()
    {
        var catalog = PermissionCatalog
            .All.Select(definition =>
                Permission.Seed(
                    definition.Id,
                    definition.Code,
                    definition.Module,
                    definition.Description,
                    definition.IsCustomerPortal,
                    definition.IsAssignableByTenant,
                    definition.PlatformOnly,
                    definition.AllowedActorTypes,
                    definition.IsDangerous,
                    definition.IsReserved
                )
            )
            .ToList();

        foreach (var template in PlatformRoleTemplates.All)
        {
            var ids = template.PermissionCodes.Select(PermissionCatalog.IdOf).ToList();
            var result = PermissionCeiling.Validate(catalog, ids, new HashSet<string>(), PlatformTenant.Id);
            Assert.True(result.IsSuccess, $"{template.Code}: {result.Error?.Message}");
        }
    }

    [Fact]
    public void Template_role_is_editable_and_marked()
    {
        var role = Role.CreateFromTemplate(PlatformTenant.Id, PlatformRoleTemplates.Support).Value;

        Assert.Equal("support", role.TemplateCode);
        Assert.False(role.IsSystem);
        Assert.Equal(UserActorType.PlatformAdmin, role.TargetActorType);
        Assert.True(role.Update("Support Tier 1", null).IsSuccess);
        Assert.All(
            PlatformRoleTemplates.All,
            template => Assert.True(Role.CreateFromTemplate(PlatformTenant.Id, template).IsSuccess, template.Code)
        );
    }
}
