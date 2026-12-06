using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// Siempre la oficina de plataforma, de forma explícita: no depende del tenant del contexto. Sin borrado.
public sealed class PlatformAccessReviewRepository(AuthDbContext db) : IPlatformAccessReviewRepository
{
    public Task<PlatformAccessReview?> GetAsync(Guid id, CancellationToken ct) =>
        Reviews().AsNoTracking().Include(review => review.Decisions).FirstOrDefaultAsync(review => review.Id == id, ct);

    public async Task<IReadOnlyList<PlatformAccessReview>> ListAsync(CancellationToken ct) =>
        await Reviews().AsNoTracking().OrderByDescending(review => review.ReviewedAtUtc).ToListAsync(ct);

    // Mismo criterio que la lista de firmas del aviso: PlatformAdmin activo de la oficina de plataforma.
    public async Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct) =>
        await db
            .Users.IgnoreQueryFilters()
            .Where(user =>
                user.TenantId == PlatformTenant.Id && user.ActorType == UserActorType.PlatformAdmin && user.IsActive
            )
            .Select(user => user.Id)
            .ToListAsync(ct);

    public async Task AddAsync(PlatformAccessReview review, CancellationToken ct) =>
        await db.PlatformAccessReviews.AddAsync(review, ct);

    private IQueryable<PlatformAccessReview> Reviews() =>
        db.PlatformAccessReviews.IgnoreQueryFilters().Where(review => review.TenantId == PlatformTenant.Id);
}
