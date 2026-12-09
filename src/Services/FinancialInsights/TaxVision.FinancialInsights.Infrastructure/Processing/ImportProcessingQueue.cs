using System.Data;
using BuildingBlocks.TenantTimeZones;
using BuildingBlocks.TimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;
using TaxVision.FinancialInsights.Infrastructure.Persistence;

namespace TaxVision.FinancialInsights.Infrastructure.Processing;

public sealed record ClaimCandidate(Guid DocumentId, Guid TenantId);

/// <summary>Documento que sigue esperando el escaneo de su archivo.</summary>
public sealed record PendingScan(
    Guid DocumentId,
    Guid TenantId,
    Guid FileId,
    Guid CustomerId,
    DateTime WaitingSinceUtc
);

/// <summary>Cola del worker sobre ImportDocuments. Lecturas y la toma atómica; el resto pasa por el agregado.</summary>
public sealed class ImportProcessingQueue(FinancialInsightsDbContext db)
{
    /// <summary>Documentos listos de tenants con plan local. Sin fila de plan esperan, no se rechazan.</summary>
    public async Task<IReadOnlyList<ClaimCandidate>> ListClaimCandidatesAsync(int take, CancellationToken ct) =>
        await db
            .ImportDocuments.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(d =>
                d.Status == ImportDocumentStatus.Ready
                && db.TenantEntitlementsProjections.IgnoreQueryFilters().Any(e => e.TenantId == d.TenantId)
            )
            .OrderBy(d => d.UpdatedAtUtc)
            .Take(take)
            .Select(d => new ClaimCandidate(d.Id, d.TenantId))
            .ToListAsync(ct);

    /// <summary>
    /// Toma atómica Ready → Processing (el mismo paso que <c>ImportBatch.StartProcessing</c>) en un solo UPDATE
    /// condicionado, para que dos workers nunca tomen el mismo documento.
    /// </summary>
    public async Task<bool> TryClaimAsync(ClaimCandidate candidate, CancellationToken ct) =>
        await db
            .ImportDocuments.IgnoreQueryFilters()
            .Where(d =>
                d.Id == candidate.DocumentId
                && d.TenantId == candidate.TenantId
                && d.Status == ImportDocumentStatus.Ready
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(d => d.Status, ImportDocumentStatus.Processing)
                        .SetProperty(d => d.UpdatedAtUtc, DateTime.UtcNow),
                ct
            ) == 1;

    /// <summary>Documentos que quedaron en Processing por un worker caído.</summary>
    public async Task<IReadOnlyList<ClaimCandidate>> ListInterruptedAsync(
        DateTime olderThanUtc,
        int take,
        CancellationToken ct
    ) =>
        await db
            .ImportDocuments.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(d => d.Status == ImportDocumentStatus.Processing && d.UpdatedAtUtc < olderThanUtc)
            .OrderBy(d => d.UpdatedAtUtc)
            .Take(take)
            .Select(d => new ClaimCandidate(d.Id, d.TenantId))
            .ToListAsync(ct);

    /// <summary>
    /// Documentos que esperan el escaneo desde antes de <paramref name="olderThanUtc"/>, del más viejo al más nuevo.
    /// Mientras esperan no cambian, así que <c>UpdatedAtUtc</c> es el momento en que se registraron.
    /// </summary>
    public async Task<IReadOnlyList<PendingScan>> ListAwaitingScanAsync(
        DateTime olderThanUtc,
        int take,
        CancellationToken ct
    ) =>
        await (
            from document in db.ImportDocuments.IgnoreQueryFilters().AsNoTracking()
            join batch in db.ImportBatches.IgnoreQueryFilters().AsNoTracking() on document.BatchId equals batch.Id
            where document.Status == ImportDocumentStatus.AwaitingScan && document.UpdatedAtUtc < olderThanUtc
            orderby document.UpdatedAtUtc, document.Id
            select new PendingScan(
                document.Id,
                document.TenantId,
                document.FileId,
                batch.CustomerId,
                document.UpdatedAtUtc
            )
        )
            .Take(take)
            .ToListAsync(ct);

    /// <summary>Tenants con documentos listos que esperan la fila del plan (el worker intenta repararla).</summary>
    public async Task<IReadOnlyList<Guid>> ListTenantsWaitingForPlanAsync(int take, CancellationToken ct) =>
        await db
            .ImportDocuments.IgnoreQueryFilters()
            .Where(d =>
                d.Status == ImportDocumentStatus.Ready
                && !db.TenantEntitlementsProjections.IgnoreQueryFilters().Any(e => e.TenantId == d.TenantId)
            )
            .Select(d => d.TenantId)
            .Distinct()
            .Take(take)
            .ToListAsync(ct);

    /// <summary>
    /// Tenants conocidos localmente (directorio de oficinas o con lotes) sin fila de plan o con una anterior a
    /// <paramref name="staleBeforeUtc"/>. Primero los que no tienen fila.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ListTenantsToRefreshAsync(
        DateTime staleBeforeUtc,
        int take,
        CancellationToken ct
    )
    {
        var known = db
            .TenantDirectoryProjections.IgnoreQueryFilters()
            .Select(t => t.TenantId)
            .Union(db.ImportBatches.IgnoreQueryFilters().Select(b => b.TenantId));
        var plans = db.TenantEntitlementsProjections.IgnoreQueryFilters();
        return await known
            .Where(tenantId => !plans.Any(e => e.TenantId == tenantId && e.UpdatedAtUtc >= staleBeforeUtc))
            .OrderBy(tenantId => plans.Any(e => e.TenantId == tenantId))
            .Take(take)
            .ToListAsync(ct);
    }

    public async Task<ProcessingContext?> LoadContextAsync(Guid tenantId, Guid documentId, CancellationToken ct)
    {
        var batch = await db
            .ImportBatches.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.Documents.Any(d => d.Id == documentId))
            .Select(b => new
            {
                b.CustomerId,
                FileId = b.Documents.Where(d => d.Id == documentId).Select(d => d.FileId).First(),
            })
            .SingleOrDefaultAsync(ct);
        if (batch is null)
            return null;

        var tenant = await db
            .TenantDirectoryProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.TenantId == tenantId, ct);
        var customer = await db
            .CustomerDirectoryProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.TenantId == tenantId && c.CustomerId == batch.CustomerId, ct);
        var plan = await db
            .TenantEntitlementsProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.TenantId == tenantId, ct);
        return new ProcessingContext(batch.CustomerId, batch.FileId, tenant, customer, plan);
    }

    /// <summary>
    /// Reserva serializable del cupo mensual antes de llamar al modelo. <c>false</c> si el documento ya tuvo un intento
    /// (no se cobra dos veces) o si el tenant agotó su cupo del mes.
    /// </summary>
    public async Task<bool> TryReserveAsync(
        Guid tenantId,
        Guid documentId,
        string model,
        int monthlyLimit,
        CancellationToken ct
    )
    {
        if (monthlyLimit < 1)
            return false;
        var now = DateTime.UtcNow;
        // P11: el mes del cupo empieza el día de alta de la suscripción a medianoche de la oficina.
        var anchor = await db
            .TenantEntitlementsProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.TenantId == tenantId)
            .Select(e => e.UsagePeriodAnchorUtc)
            .FirstOrDefaultAsync(ct);
        var zoneId = await db.Set<TenantTimeZoneProjection>()
            .AsNoTracking()
            .Where(z => z.TenantId == tenantId)
            .Select(z => z.TimeZoneId)
            .FirstOrDefaultAsync(ct);
        var month = MonthlyUsagePeriod.StartUtc(now, anchor, ResolvedTimeZone.Resolve(zoneId));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var reservations = db.AiProcessingReservations.IgnoreQueryFilters();
        if (await reservations.AnyAsync(r => r.TenantId == tenantId && r.ImportDocumentId == documentId, ct))
            return false;
        if (await reservations.CountAsync(r => r.TenantId == tenantId && r.MonthStartUtc == month, ct) >= monthlyLimit)
            return false;
        var reservation = AiProcessingReservation.Create(tenantId, documentId, model, now, month);
        if (reservation.IsFailure)
            return false;
        db.AiProcessingReservations.Add(reservation.Value);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }

    /// <summary>
    /// PB-14: el procesamiento con IA del documento falló, así que no consume cupo. Solo se libera una reserva sin
    /// uso registrado; la que ya registró tokens se queda.
    /// </summary>
    public async Task ReleaseAsync(Guid tenantId, Guid documentId, CancellationToken ct)
    {
        var reservation = await db
            .AiProcessingReservations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(
                r => r.TenantId == tenantId && r.ImportDocumentId == documentId && r.CompletedAtUtc == null,
                ct
            );
        if (reservation is null)
            return;
        db.AiProcessingReservations.Remove(reservation);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}

public sealed record ProcessingContext(
    Guid CustomerId,
    Guid FileId,
    TenantDirectoryProjection? Tenant,
    CustomerDirectoryProjection? Customer,
    TenantEntitlementsProjection? Plan
);

public enum DocumentAccess
{
    Allowed,
    Pending,
    Revoked,
}

/// <summary>
/// Misma regla que el API: oficina activa, cliente activo y módulo habilitado. Una fila de plan ausente no es un
/// rechazo (el API no habría aceptado el lote): el documento vuelve a la cola hasta que llegue el plan.
/// </summary>
public static class DocumentProcessingAccess
{
    public static DocumentAccess Evaluate(
        TenantDirectoryProjection? tenant,
        CustomerDirectoryProjection? customer,
        TenantEntitlementsProjection? plan
    )
    {
        if (tenant is { IsActive: false } || customer is not { IsActive: true })
            return DocumentAccess.Revoked;
        if (plan is null)
            return DocumentAccess.Pending;
        return plan.HasModule(FinancialEntitlements.Module) ? DocumentAccess.Allowed : DocumentAccess.Revoked;
    }
}
