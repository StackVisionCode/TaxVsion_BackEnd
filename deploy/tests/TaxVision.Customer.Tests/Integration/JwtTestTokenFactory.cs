using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.Authorization;
using BuildingBlocks.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="CustomerApiFactory"/> (nunca
/// un secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <see cref="BuildingBlocks.ActorTypeAuthorization.ClaimsPrincipalExtensions.TryGetTenantId"/>/
/// <c>TryGetUserId</c>, <c>[AllowActorTypes]</c> y <c>[HasPermission]</c>. El operador ya no se salta el chequeo
/// de permiso: <see cref="Mint"/> le siembra todos los permisos de Customer en versión 0 (el token no lleva
/// <c>perm_v</c>), así lo que decide cada prueba es el tipo de actor o el caso de uso, no la falta del permiso.
/// </summary>
public static class JwtTestTokenFactory
{
    private static readonly string[] AllCustomerPermissions = typeof(CustomersPermissions)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToArray();

    /// <summary>Siembra los permisos en la base del host dado (un host derivado puede usar otra base).</summary>
    public static void GrantAllCustomerPermissions(IServiceProvider services, Guid tenantId, Guid userId)
    {
        using var scope = services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<IUserPermissionsProjectionWriter>()
            .PersistSnapshotAsync(tenantId, userId, new RemotePermissionsSnapshot(0, AllCustomerPermissions, []))
            .GetAwaiter()
            .GetResult();
    }

    public static string Mint(CustomerApiFactory factory, Guid tenantId, Guid userId)
    {
        GrantAllCustomerPermissions(factory.Services, tenantId, userId);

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
