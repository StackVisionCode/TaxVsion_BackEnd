using TaxVision.Auth.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.Auth.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Auth niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission()
    {
        var options = new PlatformAuthorizationMatrixOptions();

        // El operador actúa sobre sí mismo (mismas excepciones que PlatformEndpointFitnessTests).
        options.WithoutPermission["PlatformAttestationsController.GetCurrent"] = "Leer el aviso §7216 vigente.";
        options.WithoutPermission["PlatformAttestationsController.SignCurrent"] = "Firmar el aviso §7216.";
        options.WithoutPermission["PlatformConsoleAuthController.EnrollMfa"] = "Enrolar su autenticador.";
        options.WithoutPermission["PlatformConsoleAuthController.Logout"] = "Cerrar su sesión de consola.";

        // Login de la consola: anónimo por definición; lo protegen la contraseña, la MFA y el cupo pre-auth del Gateway.
        options.Anonymous["PlatformConsoleAuthController.Login"] = "Login de la consola.";
        options.Anonymous["PlatformConsoleAuthController.VerifyMfa"] = "Segundo paso con el token de desafío.";
        options.Anonymous["PlatformConsoleAuthController.Refresh"] = "Renovación con refresh token.";
        options.Anonymous["PlatformConsoleAuthController.Takeover"] = "Toma de sesión con el ticket del login.";

        await PlatformAuthorizationMatrix.AssertAsync(typeof(PlatformOperatorsController).Assembly, options);
    }
}
