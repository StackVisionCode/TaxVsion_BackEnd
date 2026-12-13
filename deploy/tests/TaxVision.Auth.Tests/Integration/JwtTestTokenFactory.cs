using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="AuthApiFactory"/> (nunca un
/// secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <c>User.TryGetTenantId</c>/<c>TryGetUserId</c> — mismo patrón que
/// <c>TaxVision.Billing.Tests.Integration.JwtTestTokenFactory</c> (Fase 4.11).
/// </summary>
public static class JwtTestTokenFactory
{
    public static string Mint(AuthApiFactory factory, Guid tenantId, Guid userId, string actorType = "PlatformAdmin") =>
        Mint(factory.JwtSecret, tenantId, userId, factory.JwtIssuer, factory.JwtAudience, actorType);

    public static string Mint(
        string secret,
        Guid tenantId,
        Guid userId,
        string issuer = "TaxVision.Auth",
        string audience = "TaxVision.Services",
        string actorType = "PlatformAdmin"
    )
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("actor_type", actorType),
            new Claim(ClaimTypes.Role, actorType),
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
