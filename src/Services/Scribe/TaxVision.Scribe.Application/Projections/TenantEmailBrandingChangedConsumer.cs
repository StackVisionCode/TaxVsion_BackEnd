using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Application.Projections;

/// <summary>
/// SCR-PB: la oficina guardó su marca de correo en Tenant. Estado completo ordenado por versión: una igual o menor se
/// ignora (idempotente). La primera crea la fila.
/// </summary>
public static class TenantEmailBrandingChangedConsumer
{
    public static async Task Handle(
        TenantEmailBrandingChangedIntegrationEvent evt,
        ITenantEmailBrandRefRepository repository,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantEmailBrandRef> logger,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            var existing = await repository.GetByTenantIdAsync(evt.TenantId, ct);
            var row = existing ?? TenantEmailBrandRef.Create(evt.TenantId);
            if (!row.Apply(ToValues(evt), DateTime.UtcNow))
            {
                logger.LogInformation(
                    "Tenant {TenantId} email branding v{Version} ignored (stale).",
                    evt.TenantId,
                    evt.Version
                );
                return;
            }

            if (existing is null)
                await repository.AddAsync(row, ct);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }

    private static TenantEmailBrandValues ToValues(TenantEmailBrandingChangedIntegrationEvent evt) =>
        new(
            evt.Version,
            evt.PrimaryColor,
            evt.AccentColor,
            evt.HeaderStyle,
            evt.ShowPhone,
            evt.ShowEmail,
            evt.ShowWebsite,
            evt.ShowBookingLink,
            evt.ShowAddress,
            evt.SignatureLine,
            evt.FooterNote
        );
}
