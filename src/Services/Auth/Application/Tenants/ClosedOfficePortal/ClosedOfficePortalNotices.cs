using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Platform;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Tenants.ClosedOfficePortal;

/// <summary>La política del plazo de descarga del portal (una sola fila).</summary>
public interface IClosedOfficePortalPolicyRepository
{
    Task<ClosedOfficePortalPolicy?> GetAsync(CancellationToken ct = default);

    Task AddAsync(ClosedOfficePortalPolicy policy, CancellationToken ct = default);
}

/// <summary>Cliente activo del portal de una oficina, con lo justo para avisarle.</summary>
public sealed record ClosedOfficePortalClient(Guid UserId, string Email, string? FirstName);

public interface IClosedOfficePortalClients
{
    Task<IReadOnlyList<ClosedOfficePortalClient>> ListActiveAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>
/// CP-09 (D-91): al cerrar la oficina fija el plazo de descarga de sus clientes del portal y arma un aviso por cliente.
/// Solo el cierre abre el plazo (suspender no); reactivar lo borra; un re-anuncio del mismo cierre no lo mueve ni
/// repite avisos. No guarda ni publica: el consumer guarda primero y publica después.
/// </summary>
public sealed class ClosedOfficePortalNotices(
    IClosedOfficePortalPolicyRepository policies,
    IClosedOfficePortalClients clients,
    IPlatformSettings platform,
    ClosedTenantExportWindow exportWindow
)
{
    private const string ClosedStatus = "Closed";

    public async Task<IReadOnlyList<ClosedOfficePortalNoticeRequestedIntegrationEvent>> ApplyAsync(
        Tenant tenant,
        TenantStatusChangedIntegrationEvent evt,
        string correlationId,
        CancellationToken ct
    )
    {
        if (evt.IsActive)
        {
            tenant.SetPortalDownloadWindow(null);
            return [];
        }

        // Con la bandera apagada nadie podría entrar: ni plazo ni correo que lo prometa.
        if (
            !exportWindow.Enabled
            || !string.Equals(evt.Status, ClosedStatus, StringComparison.Ordinal)
            || tenant.PortalDownloadEndsAtUtc is not null
        )
            return [];

        var policy = await policies.GetAsync(ct) ?? ClosedOfficePortalPolicy.CreateDefault(evt.OccurredOn);
        var endsAt = policy.WindowEndsAt(evt.OccurredOn);
        tenant.SetPortalDownloadWindow(endsAt);

        var host = platform.Current.TenantHost(tenant.SubDomain);
        var recipients = await clients.ListActiveAsync(tenant.Id, ct);
        return
        [
            .. recipients.Select(client => new ClosedOfficePortalNoticeRequestedIntegrationEvent
            {
                EventId = NoticeId(tenant.Id, client.UserId, endsAt),
                TenantId = tenant.Id,
                CorrelationId = correlationId,
                UserId = client.UserId,
                Email = client.Email,
                FirstName = client.FirstName,
                OfficeName = tenant.Name,
                OfficeHost = host,
                AccessEndsAtUtc = endsAt,
            }),
        ];
    }

    // Mismo cierre y cliente, mismo id: el correo no se repite si el aviso se reintenta.
    private static Guid NoticeId(Guid tenantId, Guid userId, DateTime endsAtUtc)
    {
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes($"closed-office-portal:{tenantId:N}:{userId:N}:{endsAtUtc.Ticks}")
        );
        return new Guid(hash.AsSpan(0, 16));
    }
}
