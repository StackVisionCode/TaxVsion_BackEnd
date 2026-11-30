using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Domain.Offices;

namespace TaxVision.Documents.Application.Projections;

/// <summary>
/// PRC-03: guarda el idioma de la oficina desde el perfil de Tenant, para que el recibo salga en ese idioma.
/// Ordenado por <c>Version</c> e idempotente: un perfil repetido o viejo no cambia nada.
/// </summary>
public static class OfficeLanguageProjectionConsumer
{
    public static async Task Handle(
        TenantProfileChangedIntegrationEvent evt,
        IOfficeLanguageRefRepository languages,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        TimeProvider clock,
        ILogger<OfficeLanguageRef> logger,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            if (!BelongsToItsTenant(evt))
            {
                logger.LogWarning("TenantProfileChanged {EventId} without a matching tenant; ignoring.", evt.EventId);
                return;
            }

            var nowUtc = clock.GetUtcNow().UtcDateTime;
            var current = await languages.GetAsync(evt.ProfileTenantId, ct);
            if (current is null)
                await languages.AddAsync(
                    OfficeLanguageRef.Create(evt.ProfileTenantId, evt.DefaultLanguage, evt.Version, nowUtc),
                    ct
                );
            else if (!current.Apply(evt.DefaultLanguage, evt.Version, nowUtc))
                return; // repetido o más viejo que lo proyectado

            await unitOfWork.SaveChangesAsync(ct);
            logger.LogInformation(
                "Office language of tenant {TenantId} projected from profile v{Version}.",
                evt.ProfileTenantId,
                evt.Version
            );
        }
    }

    // El perfil es de la oficina del sobre: un tenant vacío o distinto no se proyecta.
    private static bool BelongsToItsTenant(TenantProfileChangedIntegrationEvent evt) =>
        evt.ProfileTenantId != Guid.Empty && evt.TenantId == evt.ProfileTenantId;
}
