using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>PW-05: cambios de plan propuestos por un operador, siempre de UNA oficina.</summary>
public interface IOperatorPlanChangeProposalRepository
{
    Task AddAsync(OperatorPlanChangeProposal proposal, CancellationToken ct = default);

    /// <summary>Las pendientes de la oficina (vencidas incluidas), para reemplazarlas o mostrarlas.</summary>
    Task<IReadOnlyList<OperatorPlanChangeProposal>> ListPendingAsync(Guid tenantId, CancellationToken ct = default);

    Task<OperatorPlanChangeProposal?> GetAsync(Guid tenantId, Guid proposalId, CancellationToken ct = default);
}
