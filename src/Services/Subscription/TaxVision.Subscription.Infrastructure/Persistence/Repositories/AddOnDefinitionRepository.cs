using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class AddOnDefinitionRepository(SubscriptionDbContext db) : IAddOnDefinitionRepository
{
    public async Task<IReadOnlyList<AddOnDefinition>> GetPublishedAsync(CancellationToken ct = default) =>
        await WithChildren(db.AddOnDefinitions.AsNoTracking())
            .Where(definition => definition.Status == AddOnDefinitionStatus.Published)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AddOnDefinition>> GetAllAsync(CancellationToken ct = default) =>
        await WithChildren(db.AddOnDefinitions.AsNoTracking())
            .OrderBy(definition => definition.Category)
            .ToListAsync(ct);

    public Task<AddOnDefinition?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        var addOnCodeResult = AddOnCode.Create(code);
        if (addOnCodeResult.IsFailure)
            return Task.FromResult<AddOnDefinition?>(null);

        var addOnCode = addOnCodeResult.Value;
        return WithChildren(db.AddOnDefinitions.AsNoTracking())
            .FirstOrDefaultAsync(definition => definition.Code == addOnCode, ct);
    }

    public Task<AddOnDefinition?> GetByIdAsync(Guid addOnDefinitionId, CancellationToken ct = default) =>
        WithChildren(db.AddOnDefinitions.AsNoTracking())
            .FirstOrDefaultAsync(definition => definition.Id == addOnDefinitionId, ct);

    public async Task AddAsync(AddOnDefinition definition, CancellationToken ct = default) =>
        await db.AddOnDefinitions.AddAsync(definition, ct);

    // Trackeado (sin AsNoTracking) para editar precios y persistir.
    public Task<AddOnDefinition?> GetByIdForUpdateAsync(Guid addOnDefinitionId, CancellationToken ct = default) =>
        WithChildren(db.AddOnDefinitions).FirstOrDefaultAsync(definition => definition.Id == addOnDefinitionId, ct);

    private static IQueryable<AddOnDefinition> WithChildren(IQueryable<AddOnDefinition> query) =>
        query
            .Include(definition => definition.Features)
            .Include(definition => definition.Entitlements)
            .Include(definition => definition.PriceTiers);
}
