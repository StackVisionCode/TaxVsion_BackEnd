using System.Net;
using System.Net.Http.Headers;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;

namespace TaxVision.Gateway.PlatformSystem;

public enum PermissionCheck
{
    Allowed,
    Denied,

    /// <summary>Auth no respondió: se cierra (503), nunca se deja pasar.</summary>
    Unavailable,
}

/// <summary>¿El operador tiene este permiso? El Gateway no tiene proyección de permisos (A-3): le pregunta a Auth.</summary>
public interface IPlatformPermissionChecker
{
    Task<PermissionCheck> CheckAsync(
        Guid operatorUserId,
        int permissionsVersion,
        string permission,
        CancellationToken ct
    );
}

/// <summary>
/// Pide a Auth la foto de permisos del operador (<c>internal/.../permissions-snapshot</c>, con token de servicio) y la
/// guarda un minuto por operador y versión de permisos (<c>perm_v</c> del token): un cambio de roles sube la versión
/// y deja la caché atrás. Sin respuesta de Auth no se cachea nada.
/// </summary>
public sealed class AuthPlatformPermissionChecker(
    IHttpClientFactory httpClients,
    IServiceTokenAcquirer tokens,
    IOptions<PlatformSystemOptions> options,
    ILogger<AuthPlatformPermissionChecker> logger
) : IPlatformPermissionChecker
{
    public const string HttpClientName = GatewayServiceTokenAcquirer.HttpClientName;

    private readonly ExpiringValueCache<(Guid, int), IReadOnlySet<string>> _cache = new(TimeSpan.Zero);

    public async Task<PermissionCheck> CheckAsync(
        Guid operatorUserId,
        int permissionsVersion,
        string permission,
        CancellationToken ct
    )
    {
        try
        {
            var granted = await _cache.GetOrCreateAsync(
                (operatorUserId, permissionsVersion),
                async innerCt =>
                    (
                        await FetchAsync(operatorUserId, innerCt),
                        DateTime.UtcNow.AddSeconds(Math.Max(1, options.Value.PermissionCacheSeconds))
                    ),
                ct
            );
            return granted.Contains(permission) ? PermissionCheck.Allowed : PermissionCheck.Denied;
        }
        catch (PermissionSnapshotUnavailableException)
        {
            return PermissionCheck.Unavailable;
        }
    }

    private async Task<IReadOnlySet<string>> FetchAsync(Guid operatorUserId, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(PlatformTenant.Id, ct);
        if (string.IsNullOrEmpty(token))
            throw new PermissionSnapshotUnavailableException();

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"internal/tenants/{PlatformTenant.Id:D}/users/{operatorUserId:D}/permissions-snapshot"
            );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, ct);

            // Operador inexistente o inactivo: sin permisos (se cachea igual, por un minuto).
            if (
                response.StatusCode
                is HttpStatusCode.NotFound
                    or HttpStatusCode.BadRequest
                    or HttpStatusCode.Conflict
                    or HttpStatusCode.UnprocessableEntity
            )
                return new HashSet<string>();
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Auth answered {Status} to the operator permission check.", (int)response.StatusCode);
                throw new PermissionSnapshotUnavailableException();
            }

            var snapshot = await response.Content.ReadFromJsonAsync<SnapshotDto>(ct);
            return (snapshot?.PermissionCodes ?? []).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Auth did not answer the operator permission check.");
            throw new PermissionSnapshotUnavailableException();
        }
    }

    private sealed record SnapshotDto(int PermissionsVersion, IReadOnlyList<string> PermissionCodes);

    private sealed class PermissionSnapshotUnavailableException : Exception;
}
