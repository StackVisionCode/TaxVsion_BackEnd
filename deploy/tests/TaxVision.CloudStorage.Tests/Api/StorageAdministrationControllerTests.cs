using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.CloudStorage.Api.Controllers;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>El backfill de carpetas de sistema es una reparación de plataforma: solo operador y con su permiso.</summary>
public sealed class StorageAdministrationControllerTests
{
    private static readonly MethodInfo Backfill = typeof(StorageAdministrationController).GetMethod(
        nameof(StorageAdministrationController.BackfillSystemFolders)
    )!;

    [Fact]
    public void Backfill_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            typeof(StorageAdministrationController)
                .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                .Concat(Backfill.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );

    [Fact]
    public void Backfill_is_for_platform_operators_only() =>
        Assert.Equal(
            [ActorType.PlatformAdmin],
            Assert.Single(Backfill.GetCustomAttributes<AllowActorTypesAttribute>()).ActorTypes
        );

    [Fact]
    public void Dry_run_defaults_to_true() =>
        Assert.Equal(true, Backfill.GetParameters().Single(p => p.Name == "dryRun").DefaultValue);
}
