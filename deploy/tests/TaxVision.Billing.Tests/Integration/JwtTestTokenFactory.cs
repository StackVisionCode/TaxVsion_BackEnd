using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.Authorization;
using BuildingBlocks.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Billing.Api.Authorization;

namespace TaxVision.Billing.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="BillingApiFactory"/> (nunca
/// un secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <c>User.TryGetTenantId</c>/<c>TryGetUserId</c> — Billing no tiene ActorTypeAuthorization ni
/// [HasPermission] wireado (ver doc-comment de <c>RateLimitPolicyCatalog</c>, Fase 4.11), solo
/// [Authorize] + el token JWT verificado, así que basta con <c>tenant_id</c>/<c>sub</c> válidos.
/// Mismo patrón que <c>TaxVision.Subscription.Tests.Integration.JwtTestTokenFactory</c> (Fase
/// 4.10).
/// </summary>
public static class JwtTestTokenFactory
{
    private static readonly string[] AllInvoicingPermissions = typeof(InvoicingPermissions)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToArray();

    /// <summary>Operador de prueba: ya no se salta el permiso (F0-09), así que se le siembran los de facturación
    /// en versión 0 (el token no lleva <c>perm_v</c>).</summary>
    public static string Mint(BillingApiFactory factory, Guid tenantId, Guid userId)
    {
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<IUserPermissionsProjectionWriter>()
                .PersistSnapshotAsync(tenantId, userId, new RemotePermissionsSnapshot(0, AllInvoicingPermissions, []))
                .GetAwaiter()
                .GetResult();
        }
        return MintActor(factory, tenantId, userId, "PlatformAdmin");
    }

    /// <summary>Otro actor (p. ej. TenantEmployee): no esquiva [HasPermission], que lee la proyección local.</summary>
    public static string MintActor(BillingApiFactory factory, Guid tenantId, Guid userId, string actorType)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("actor_type", actorType),
            new Claim(ClaimTypes.Role, actorType),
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
