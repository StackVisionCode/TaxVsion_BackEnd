using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Purge;

/// <summary>
/// PB-07: borra los estados de cuenta del cliente (lotes y documentos), los movimientos extraídos con su historial y
/// sus filas de directorio y asignación. Los binarios los borra CloudStorage. Quedan, sin datos personales, el
/// consumo de IA (cupo del mes) y el rastro de descargas (quién y cuándo), ya sin enlace al cliente.
/// </summary>
public sealed class FinancialInsightsCustomerErasureParticipant(FinancialInsightsDbContext db)
    : ICustomerErasureParticipant
{
    public const string ServiceName = "FinancialInsights";

    /// <summary>Lo que se conserva sin el cliente: consumo de IA (cupo y costo) y rastro de descargas.</summary>
    public const string AiUsageAndExportTrail = "AiUsageAndExportTrail";

    public string Service => ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var movements = db
            .FinancialMovements.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.CustomerId == customerId);
        var batches = db
            .ImportBatches.IgnoreQueryFilters()
            .Where(b => b.TenantId == tenantId && b.CustomerId == customerId);

        // El cupo de IA sigue contando, pero la reserva deja de apuntar a un documento del cliente.
        long anonymized = await db
            .AiProcessingReservations.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && db.ImportDocuments.IgnoreQueryFilters()
                    .Any(d => d.Id == r.ImportDocumentId && batches.Any(b => b.Id == d.BatchId))
            )
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ImportDocumentId, r => Guid.NewGuid()), ct);
        // Quién descargó y cuándo queda; de qué cliente y qué fechas, no.
        anonymized += await db
            .MovementExportRecords.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(e => e.CustomerId, Guid.Empty)
                        .SetProperty(e => e.FromDate, (DateOnly?)null)
                        .SetProperty(e => e.ToDate, (DateOnly?)null),
                ct
            );

        long deleted = await db
            .FinancialMovementChanges.IgnoreQueryFilters()
            .Where(c => movements.Any(m => m.Id == c.MovementId))
            .ExecuteDeleteAsync(ct);
        deleted += await movements.ExecuteDeleteAsync(ct);
        deleted += await db
            .ImportDocuments.IgnoreQueryFilters()
            .Where(d => batches.Any(b => b.Id == d.BatchId))
            .ExecuteDeleteAsync(ct);
        deleted += await batches.ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerDirectoryProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(anonymized, deleted, Retained: anonymized > 0 ? [AiUsageAndExportTrail] : []);
    }
}
