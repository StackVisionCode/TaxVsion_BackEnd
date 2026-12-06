using System.Reflection;
using TaxVision.Postmaster.Api.Authorization;
using TaxVision.Postmaster.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.Postmaster.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Postmaster niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission() =>
        await PlatformAuthorizationMatrix.AssertAsync(
            typeof(MessagesController).Assembly,
            new PlatformAuthorizationMatrixOptions
            {
                // [OperatorHasPermission] acepta cualquiera de sus permisos.
                ExtraPermissions = action =>
                    action.MethodInfo.GetCustomAttribute<OperatorHasPermissionAttribute>()?.Permissions ?? [],
            }
        );
}
