using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Notes.Api.Controllers;
using Xunit;

namespace TaxVision.Notes.Tests.Api;

/// <summary>Reposición de plataforma de Notes: permiso de reparación y simulación por defecto.</summary>
public sealed class NotesAdminControllerTests
{
    private static readonly MethodInfo Redeclare = typeof(NotesAdminController).GetMethod(
        nameof(NotesAdminController.RedeclareFileSources)
    )!;

    [Fact]
    public void Redeclare_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            typeof(NotesAdminController)
                .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(Redeclare.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );

    [Fact]
    public void Dry_run_defaults_to_true() =>
        Assert.Equal(true, Redeclare.GetParameters().Single(p => p.Name == "dryRun").DefaultValue);
}
