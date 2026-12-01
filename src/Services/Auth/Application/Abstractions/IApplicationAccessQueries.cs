using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Lecturas del acceso por aplicación: sesiones de una aplicación en una oficina, conteos y gracias vencidas.</summary>
public interface IApplicationAccessQueries
{
    /// <summary>Sesiones vivas de la oficina en ese canal cuyo dueño es de alguno de esos actores.</summary>
    Task<IReadOnlyList<UserSession>> GetActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    );

    Task<int> CountActiveSessionsAsync(Guid tenantId, ApplicationSessionScope scope, CancellationToken ct = default);

    /// <summary>Cuentas de cliente activas de la oficina (la misma cuenta sirve al portal y a la app).</summary>
    Task<int> CountActivePortalAccountsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Inv. 08 F4: invitaciones de portal pendientes y vigentes de la oficina (ocupan plaza).</summary>
    Task<int> CountPendingPortalInvitationsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Oficinas sin la app del cliente desde antes de <paramref name="lostBeforeUtc"/> que aún tienen sesiones móviles
    /// de clientes. Cross-tenant: lo usa la pasada de mantenimiento.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindTenantsWithExpiredMobileGraceAsync(
        DateTime lostBeforeUtc,
        int take,
        CancellationToken ct = default
    );
}
