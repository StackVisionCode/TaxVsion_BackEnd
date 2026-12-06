using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Billing.Api.Controllers;
using Xunit;

namespace TaxVision.Billing.Tests.Api;

/// <summary>Reposición de plataforma de Billing: permiso de reparación (no el de oficina) y simulación por defecto.</summary>
public sealed class BillingAdminControllerTests
{
    private static readonly MethodInfo Redeclare = typeof(BillingAdminController).GetMethod(
        nameof(BillingAdminController.RedeclareFileSources)
    )!;

    [Fact]
    public void Redeclare_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            typeof(BillingAdminController)
                .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(Redeclare.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );

    [Fact]
    public void Dry_run_defaults_to_true() =>
        Assert.Equal(true, Redeclare.GetParameters().Single(p => p.Name == "dryRun").DefaultValue);
}
