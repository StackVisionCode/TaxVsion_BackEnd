using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Tests.TestDoubles;

public sealed class InMemoryOperatorPlanChangeProposalRepo : IOperatorPlanChangeProposalRepository
{
    public List<OperatorPlanChangeProposal> Proposals { get; } = [];

    public Task AddAsync(OperatorPlanChangeProposal proposal, CancellationToken ct = default)
    {
        Proposals.Add(proposal);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OperatorPlanChangeProposal>> ListPendingAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<OperatorPlanChangeProposal>>(
            Proposals
                .Where(p => p.TenantId == tenantId && p.Status == OperatorPlanChangeProposalStatus.Pending)
                .ToList()
        );

    public Task<OperatorPlanChangeProposal?> GetAsync(Guid tenantId, Guid proposalId, CancellationToken ct = default) =>
        Task.FromResult(Proposals.FirstOrDefault(p => p.TenantId == tenantId && p.Id == proposalId));
}
