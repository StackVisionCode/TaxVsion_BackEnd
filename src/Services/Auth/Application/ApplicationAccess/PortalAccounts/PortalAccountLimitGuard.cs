using System.Globalization;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;

/// <summary>
/// Inv. 08 F4: cupo de clientes con acceso (portal web o app, una sola cuenta). Ocupan plaza las cuentas de portal
/// activas y las invitaciones de portal pendientes y vigentes (D1). Se revisa al invitar (las dos entradas), al aceptar y
/// al reactivar; nunca al entrar ni al renovar la sesión. Sin proyección o con cupo ilimitado, no topa (fallo abierto).
/// Interruptor de la plataforma: Off no mira, Measure deja pasar y registra, Enforce niega.
/// </summary>
public sealed class PortalAccountLimitGuard(
    ITenantPlanLimitsStore planLimits,
    IApplicationAccessQueries queries,
    IPlatformApplicationAccessPolicyRepository policies,
    AuthAuditTrail audit
)
{
    public const string Key = "clients.max_portal_accounts";

    /// <summary>Dar acceso a un cliente más (invitar o reactivar). El error, o null si cabe.</summary>
    public Task<Error?> CheckGrantAsync(Guid tenantId, Guid? actorUserId, string point, CancellationToken ct) =>
        CheckAsync(tenantId, actorUserId, point, alreadyCounted: 0, ct);

    /// <summary>Aceptar una invitación pendiente: ya ocupa su plaza; solo falla en carreras o tras bajar de plan.</summary>
    public Task<Error?> CheckAcceptAsync(Guid tenantId, Guid? actorUserId, CancellationToken ct) =>
        CheckAsync(tenantId, actorUserId, "invitation_accept", alreadyCounted: 1, ct);

    /// <summary>Consumo para «Plan &amp; usage»: activas (usado) y pendientes (reservado). Solo informa.</summary>
    public async Task<TenantUsageSummaryChangedIntegrationEvent> UsageAsync(
        Guid tenantId,
        string correlationId,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        return new TenantUsageSummaryChangedIntegrationEvent
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            Key = Key,
            PeriodKey = "ongoing",
            PeriodStartUtc = DateTime.UnixEpoch,
            PeriodEndUtc = null,
            Used = await queries.CountActivePortalAccountsAsync(tenantId, ct),
            Reserved = await queries.CountPendingPortalInvitationsAsync(tenantId, ct),
            // Monótona por oficina: el consumidor descarta una lectura más vieja.
            Sequence = now.Ticks,
            MeasuredAtUtc = now,
        };
    }

    private async Task<Error?> CheckAsync(
        Guid tenantId,
        Guid? actorUserId,
        string point,
        int alreadyCounted,
        CancellationToken ct
    )
    {
        var mode = await policies.GetPortalAccountLimitModeAsync(ct) ?? ApplicationAccessMode.Enforce;
        if (mode == ApplicationAccessMode.Off)
            return null;
        if ((await planLimits.GetAsync(tenantId, ct))?.MaxPortalAccounts is not { } limit)
            return null;

        var occupied =
            await queries.CountActivePortalAccountsAsync(tenantId, ct)
            + await queries.CountPendingPortalInvitationsAsync(tenantId, ct)
            - alreadyCounted;
        if (occupied < limit)
            return null;
        if (mode == ApplicationAccessMode.Enforce)
            return PortalAccountLimitErrors.LimitReached(limit);

        await audit.RecordAsync(
            tenantId,
            actorUserId,
            AuthAuditAction.PortalClientLimitWouldDeny,
            false,
            ct,
            detailsJson: string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"limit\":{limit},\"occupied\":{occupied},\"point\":\"{point}\"}}"
            )
        );
        return null;
    }
}
