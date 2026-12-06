using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Tasks.Api.Controllers;
using Xunit;

namespace TaxVision.Tasks.Tests.Api;

/// <summary>Reposición de plataforma de Tasks: permiso de reparación y simulación por defecto.</summary>
public sealed class TasksAdminControllerTests
{
    private static readonly MethodInfo Redeclare = typeof(TasksAdminController).GetMethod(
        nameof(TasksAdminController.RedeclareFileSources)
    )!;

    [Fact]
    public void Redeclare_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            typeof(TasksAdminController)
                .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(Redeclare.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );

    [Fact]
    public void Dry_run_defaults_to_true() =>
        Assert.Equal(true, Redeclare.GetParameters().Single(p => p.Name == "dryRun").DefaultValue);
}
