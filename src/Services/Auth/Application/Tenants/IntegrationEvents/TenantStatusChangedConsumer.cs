using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Application.Tenants.ClosedOfficePortal;
using Wolverine;

namespace TaxVision.Auth.Application.Tenants.IntegrationEvents;

public static class TenantStatusChangedConsumer
{
    public static async Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        ITenantRegistry tenants,
        SessionAccessCutoff accessCutoff,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        IMessageBus bus,
        ClosedOfficePortalNotices portalNotices,
        OfficeExportWithdrawal exportWithdrawal,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            // TEN-4: suspender y reactivar pueden llegar al revés.
            var tenant = await tenants.GetByIdAsync(evt.ChangedTenantId, ct);
            if (tenant is not null && !tenant.AcceptStatusVersion(evt.TenantVersion))
                return;

            await tenants.SetActiveAsync(evt.ChangedTenantId, evt.IsActive, ct);

            // V2-F5-L12: la ventana de exportación viaja con el cierre; reactivar la borra.
            tenant?.SetExportWindow(evt.IsActive ? null : evt.ExportWindowEndsAtUtc);

            // Reactivada y al día: el pedido de exportación pendiente ya no hace falta.
            var withdrawn =
                tenant is not null && evt.IsActive && !tenant.BillingAccessBlocked
                    ? await exportWithdrawal.ApplyAsync(tenant, correlationId, ct)
                    : null;

            // CP-09 (D-91): al cerrar, plazo de descarga del portal y un aviso por cliente (se publican tras guardar).
            var notices = tenant is null ? [] : await portalNotices.ApplyAsync(tenant, evt, correlationId, ct);

            // Tenant suspendido/cerrado: se cortan todas las sesiones activas. A5 (G10) — antes esto
            // revocaba SOLO en la base, así que el access token de cada usuario seguía siendo válido
            // hasta 15 minutos después de suspender el tenant. Ahora denylistea el sid y lo anuncia.
            var cut = evt.IsActive
                ? null
                : await accessCutoff.CutTenantAsync(evt.ChangedTenantId, "tenant_suspended", ct);

            await unitOfWork.SaveChangesAsync(ct);

            // APP-013: tras guardar, un SessionEnded por sesión para que Notification apague su Push.
            foreach (var session in cut?.Sessions ?? [])
                await bus.PublishAsync(
                    SessionEndedEvents.ForSession(session, "tenant_suspended", DateTime.UtcNow, correlationId)
                );

            if (withdrawn is not null)
                await bus.PublishAsync(withdrawn);

            foreach (var notice in notices)
                await bus.PublishAsync(notice);
        }
    }
}
