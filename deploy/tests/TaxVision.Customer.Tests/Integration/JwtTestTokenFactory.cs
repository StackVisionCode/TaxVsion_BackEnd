using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="CustomerApiFactory"/> (nunca
/// un secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <see cref="BuildingBlocks.ActorTypeAuthorization.ClaimsPrincipalExtensions.TryGetTenantId"/>/
/// <c>TryGetUserId</c>, <c>[AllowActorTypes]</c> y <c>[HasPermission]</c> — actor_type=PlatformAdmin
/// + rol PlatformAdmin bypasean el chequeo de permiso incluso en modo
/// <c>Authorization:PermissionsSource=Projection</c> (ver <c>ProjectionPermissionsSource.HasPermissionAsync</c>,
/// que chequea <c>IsPlatformAdmin()</c> antes que la proyección), así el test no depende de que
/// exista una fila de <c>UserPermissionsProjection</c> para el usuario sintético.
/// </summary>
public static class JwtTestTokenFactory
{
    public static string Mint(CustomerApiFactory factory, Guid tenantId, Guid userId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("actor_type", "PlatformAdmin"),
            new Claim(ClaimTypes.Role, "PlatformAdmin"),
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

    /// <summary>Token de un actor de oficina: sus permisos salen de la proyección local (versión <c>perm_v</c>).</summary>
    public static string MintOffice(
        CustomerApiFactory factory,
        Guid tenantId,
        Guid userId,
        string actorType,
        int permissionsVersion
    )
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtSecret));
        var token = new JwtSecurityToken(
            issuer: factory.JwtIssuer,
            audience: factory.JwtAudience,
            claims:
            [
                new Claim("sub", userId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("actor_type", actorType),
                new Claim(ClaimTypes.Role, actorType),
                new Claim("perm_v", permissionsVersion.ToString()),
            ],
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
