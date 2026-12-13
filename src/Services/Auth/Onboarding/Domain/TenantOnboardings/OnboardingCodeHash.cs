using System.Security.Cryptography;
using System.Text;

namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>D-63 (PW-21): huella SHA-256 del código del alta; la reserva no guarda el código en claro.</summary>
public static class OnboardingCodeHash
{
    public const int Length = 64;

    public static string Of(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant())));
}
