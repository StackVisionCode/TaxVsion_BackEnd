using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Tenants;
using Wolverine;

namespace TaxVision.Auth.Application.Sessions;

/// <summary>
/// Gracia vencida de la app del cliente (APP-014): cierra las sesiones móviles de clientes de una oficina y avisa en
/// la misma unidad. La corre el mantenimiento de Auth, una oficina por unidad, solo en <c>Enforce</c>.
/// </summary>
public static class ApplicationGraceExpirySweep
{
    /// <summary>Oficinas por lote.</summary>
    public const int BatchSize = 50;

    /// <summary>
    /// Devuelve false si no había nada que cerrar: la gracia no venció (o el derecho volvió) o ya se cerró antes.
    /// </summary>
    public static async Task<bool> CloseAsync(
        Guid tenantId,
        ITenantPlanLimitsStore planLimits,
        IApplicationAccessQueries queries,
        SessionAccessCutoff cutoff,
        IMessageBus bus,
        DateTime now,
        CancellationToken ct
    )
    {
        var access = (await planLimits.GetAsync(tenantId, ct))?.ApplicationAccess ?? TenantApplicationAccess.Inherited;
        if (access.Resolve(ClientApplication.ClientMobile, now).State != ApplicationAccessState.NotIncluded)
            return false;

        var active = await queries.GetActiveSessionsAsync(
            tenantId,
            ClientApplicationResolver.SessionScopeOf(ClientApplication.ClientMobile),
            ct
        );
        if (active.Count == 0)
            return false;

        await cutoff.ForSessionsAsync(active, ApplicationAccessErrors.AccessRemovedReason, ct);
        foreach (var session in active)
            await bus.PublishAsync(
                SessionEndedEvents.ForSession(session, ApplicationAccessErrors.AccessRemovedReason, now)
            );
        return true;
    }
}
