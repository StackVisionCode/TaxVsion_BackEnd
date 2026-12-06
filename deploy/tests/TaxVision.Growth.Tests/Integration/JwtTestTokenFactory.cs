using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Growth.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="GrowthApiFactory"/> (nunca un
/// secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <c>User.TryGetTenantId</c>/<c>TryGetUserId</c> — actor_type PlatformAdmin bypassea
/// <c>[HasPermission]</c> (<c>ActorTypeAuthorizationFilter</c>: "ActorType.PlatformAdmin siempre
/// pasa"). Mismo patrón que <c>TaxVision.PaymentClient.Tests.Integration.JwtTestTokenFactory</c>
/// (Fase 4.14).
/// </summary>
public static class JwtTestTokenFactory
{
    public static string Mint(GrowthApiFactory factory, Guid tenantId, Guid userId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("actor_type", "PlatformAdmin"),
            new Claim(ClaimTypes.Role, "PlatformAdmin"),
            // Reautenticación reciente: activar y suspender códigos la exigen.
            new Claim(ClaimNames.ReauthenticatedAt, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()),
        };

        var token = new JwtSecurityToken(
            issuer: factory.JwtIssuer,
            audience: factory.JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
