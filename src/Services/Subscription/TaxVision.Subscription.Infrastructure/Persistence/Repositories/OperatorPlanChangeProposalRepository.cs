using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: el operador la crea desde el contexto de plataforma; toda consulta filtra por la oficina.
public sealed class OperatorPlanChangeProposalRepository(SubscriptionDbContext db)
    : IOperatorPlanChangeProposalRepository
{
    public async Task AddAsync(OperatorPlanChangeProposal proposal, CancellationToken ct = default) =>
        await db.OperatorPlanChangeProposals.AddAsync(proposal, ct);

    public async Task<IReadOnlyList<OperatorPlanChangeProposal>> ListPendingAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) =>
        await db
            .OperatorPlanChangeProposals.IgnoreQueryFilters()
            .Where(proposal =>
                proposal.TenantId == tenantId && proposal.Status == OperatorPlanChangeProposalStatus.Pending
            )
            .ToListAsync(ct);

    public Task<OperatorPlanChangeProposal?> GetAsync(Guid tenantId, Guid proposalId, CancellationToken ct = default) =>
        db
            .OperatorPlanChangeProposals.IgnoreQueryFilters()
            .FirstOrDefaultAsync(proposal => proposal.TenantId == tenantId && proposal.Id == proposalId, ct);
}
