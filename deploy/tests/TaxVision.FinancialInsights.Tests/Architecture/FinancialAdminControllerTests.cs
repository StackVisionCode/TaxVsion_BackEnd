using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.FinancialInsights.Api.Controllers;
using Xunit;

namespace TaxVision.FinancialInsights.Tests.Architecture;

/// <summary>Reposición de plataforma de FinancialInsights: permiso de reparación (no el de oficina) y simulación por defecto.</summary>
public sealed class FinancialAdminControllerTests
{
    private static readonly MethodInfo Redeclare = typeof(FinancialAdminController).GetMethod(
        nameof(FinancialAdminController.RedeclareFileSources)
    )!;

    [Fact]
    public void Redeclare_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            typeof(FinancialAdminController)
                .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(Redeclare.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );

    [Fact]
    public void Dry_run_defaults_to_true() =>
        Assert.Equal(true, Redeclare.GetParameters().Single(p => p.Name == "dryRun").DefaultValue);
}
