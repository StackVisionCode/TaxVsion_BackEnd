using Microsoft.Extensions.DependencyInjection;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Tenant niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission()
    {
        var options = new PlatformAuthorizationMatrixOptions
        {
            // Misma policy que Program.cs: ticket de registro o actor PlatformAdmin.
            ConfigureServices = services =>
                services
                    .AddAuthorizationBuilder()
                    .AddPolicy(
                        "TenantRegistration",
                        policy =>
                            policy.RequireAssertion(context =>
                                context.User.HasClaim("purpose", "tenant-registration")
                                || context.User.HasClaim("actor_type", "PlatformAdmin")
                            )
                    ),
        };
        options.Anonymous["PublicPlatformSettingsController.Get"] =
            "Ajustes públicos de la plataforma (marca, enlaces legales) que leen el login y el landing.";

        await PlatformAuthorizationMatrix.AssertAsync(typeof(PlatformTenantsController).Assembly, options);
    }
}
