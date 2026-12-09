using BuildingBlocks.CustomerVisibility;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;

public sealed class FinancialMovementRepository(FinancialInsightsDbContext db) : IFinancialMovementRepository
{
    public async Task<IReadOnlyList<FinancialMovementView>> ListByDocumentsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken ct = default
    ) =>
        await db
            .FinancialMovements.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.TenantId == tenantId && documentIds.Contains(m.ImportDocumentId))
            .OrderBy(m => m.TransactionDate)
            .ThenBy(m => m.SourcePage)
            .Select(FinancialMovementProjections.ToView)
            .ToListAsync(ct);

    public Task<FinancialMovement?> GetAsync(Guid tenantId, Guid movementId, CancellationToken ct = default) =>
        db
            .FinancialMovements.IgnoreQueryFilters()
            .SingleOrDefaultAsync(m => m.TenantId == tenantId && m.Id == movementId, ct);

    public async Task<IReadOnlyList<FinancialMovement>> ListByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> movementIds,
        CancellationToken ct = default
    ) =>
        await db
            .FinancialMovements.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && movementIds.Contains(m.Id))
            .ToListAsync(ct);

    public async Task<Guid?> FindCustomerIdAsync(Guid tenantId, Guid movementId, CancellationToken ct = default) =>
        await db
            .FinancialMovements.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.Id == movementId)
            .Select(m => (Guid?)m.CustomerId)
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<FinancialMovementChangeView>> ListChangesAsync(
        Guid tenantId,
        Guid movementId,
        CancellationToken ct = default
    ) =>
        await db
            .FinancialMovementChanges.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.MovementId == movementId)
            .OrderByDescending(c => c.ChangedAtUtc)
            .ThenBy(c => c.Field)
            .Select(c => new FinancialMovementChangeView(
                c.Id,
                c.Field,
                c.OldValue,
                c.NewValue,
                c.Reason,
                c.ChangedBy,
                c.ChangedAtUtc
            ))
            .ToListAsync(ct);

    public void Add(FinancialMovement movement) => db.FinancialMovements.Add(movement);
}

public sealed class AiReservationRepository(FinancialInsightsDbContext db) : IAiReservationRepository
{
    public Task<bool> ExistsForDocumentAsync(Guid tenantId, Guid documentId, CancellationToken ct = default) =>
        db
            .AiProcessingReservations.IgnoreQueryFilters()
            .AnyAsync(r => r.TenantId == tenantId && r.ImportDocumentId == documentId, ct);

    public Task<AiProcessingReservation?> GetForDocumentAsync(
        Guid tenantId,
        Guid documentId,
        CancellationToken ct = default
    ) =>
        db
            .AiProcessingReservations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.ImportDocumentId == documentId, ct);

    public void Remove(AiProcessingReservation reservation) => db.AiProcessingReservations.Remove(reservation);
}

public sealed class FinancialAccessReader(FinancialInsightsDbContext db) : IFinancialAccessReader
{
    public Task<TenantDirectoryProjection?> FindTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .TenantDirectoryProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.TenantId == tenantId, ct);

    public Task<CustomerDirectoryProjection?> FindCustomerAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    ) =>
        db
            .CustomerDirectoryProjections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.TenantId == tenantId && c.CustomerId == customerId, ct);

    public Task<bool> IsCustomerAssignedAsync(
        Guid tenantId,
        Guid customerId,
        Guid userId,
        CancellationToken ct = default
    ) =>
        db.Set<CustomerAssignmentProjection>()
            .IgnoreQueryFilters()
            .AnyAsync(a => a.TenantId == tenantId && a.CustomerId == customerId && a.UserId == userId, ct);
}
