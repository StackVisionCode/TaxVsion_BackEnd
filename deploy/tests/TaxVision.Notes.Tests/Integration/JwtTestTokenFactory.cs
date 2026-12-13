using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BuildingBlocks.Authorization;
using BuildingBlocks.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Notes.Tests.Integration;

/// <summary>
/// Mintea un JWT HS256 firmado con el secreto de test de <see cref="NotesApiFactory"/> (nunca un
/// secreto real de Auth ni de user-secrets). Claims mínimos para pasar
/// <see cref="BuildingBlocks.ActorTypeAuthorization.ClaimsPrincipalExtensions.TryGetTenantId"/>/
/// <c>TryGetUserId</c>, <c>[AllowActorTypes]</c> y <c>[HasPermission]</c>. El operador ya no se salta el chequeo
/// de permiso: <see cref="Mint"/> le siembra todos los permisos de Notes en versión 0 (el token no lleva
/// <c>perm_v</c>), más <c>customers.view_all</c>. Mismo arreglo que en Customer.
/// </summary>
public static class JwtTestTokenFactory
{
    private static readonly string[] AllNotesPermissions = typeof(NotesPermissions)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        // Como un administrador: ve los clientes sin asignación (el filtro está encendido desde F0-01).
        .Append(CustomersPermissions.ViewAll)
        .ToArray();

    public static string Mint(NotesApiFactory factory, Guid tenantId, Guid userId)
    {
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<IUserPermissionsProjectionWriter>()
                .PersistSnapshotAsync(tenantId, userId, new RemotePermissionsSnapshot(0, AllNotesPermissions, []))
                .GetAwaiter()
                .GetResult();
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("actor_type", "TenantAdmin"),
            new Claim(ClaimTypes.Role, "TenantAdmin"),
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
