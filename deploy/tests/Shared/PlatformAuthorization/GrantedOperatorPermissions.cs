using System.Reflection;
using BuildingBlocks.Permissions;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TaxVision.Testing.PlatformAuthorization;

/// <summary>
/// Pruebas de integración con token de operador: con el «pasa todo» en Enforce el permiso sale de la
/// proyección, así que se reemplaza por una fija que le da a todo usuario los permisos pedidos.
/// </summary>
public static class GrantedOperatorPermissions
{
    public static IServiceCollection GrantPermissionsToEveryUser(
        this IServiceCollection services,
        params string[] permissions
    )
    {
        services.RemoveAll<IUserPermissionsProjectionReader>();
        services.AddSingleton<IUserPermissionsProjectionReader>(new FixedReader(permissions));
        return services;
    }

    /// <summary>Todos los permisos que declaran los [HasPermission] del ensamblado de la API.</summary>
    public static IServiceCollection GrantDeclaredPermissionsToEveryUser(
        this IServiceCollection services,
        Assembly apiAssembly
    ) => services.GrantPermissionsToEveryUser(DeclaredPermissions(apiAssembly));

    private static string[] DeclaredPermissions(Assembly apiAssembly) =>
        apiAssembly
            .GetTypes()
            .SelectMany(type =>
                type.GetCustomAttributes<HasPermissionAttribute>(inherit: true)
                    .Concat(
                        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                            .SelectMany(method => method.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
                    )
            )
            .Select(attribute => attribute.Policy!)
            .Where(policy => policy.StartsWith(HasPermissionAttribute.PolicyPrefix, StringComparison.Ordinal))
            .Select(policy => policy[HasPermissionAttribute.PolicyPrefix.Length..])
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private sealed class FixedReader(string[] permissions) : IUserPermissionsProjectionReader
    {
        // Versión 0: un token de prueba sin perm_v no queda como vencido.
        public Task<UserPermissionsSnapshot?> GetSnapshotAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<UserPermissionsSnapshot?>(new UserPermissionsSnapshot(0, permissions));
    }
}
