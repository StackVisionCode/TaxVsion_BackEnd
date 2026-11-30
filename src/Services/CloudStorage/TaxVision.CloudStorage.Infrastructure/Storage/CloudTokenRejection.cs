using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// El proveedor rechazó el token al refrescar (400 <c>invalid_grant</c>: revocado, vencido o retirado por la cuenta).
/// La conexión pasa a Revoked (ProviderRejected) y queda el aviso pendiente. Un error de configuración del
/// cliente (<c>invalid_client</c>) no es un rechazo del token.
/// </summary>
internal static class CloudTokenRejection
{
    public static async Task<bool> IsRejectedAsync(HttpResponseMessage response, CancellationToken ct) =>
        response.StatusCode == HttpStatusCode.BadRequest
        && (await response.Content.ReadAsStringAsync(ct)).Contains("invalid_grant", StringComparison.Ordinal);

    public static async Task RecordAsync(
        IServiceProvider services,
        CloudStorageDbContext db,
        TenantCloudConnection connection,
        CancellationToken ct
    )
    {
        // El aviso queda pendiente: lo publica el barrido del worker con outbox.
        services.GetRequiredService<CloudConnectionLifecycle>().RejectByProvider(connection, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
    }
}
