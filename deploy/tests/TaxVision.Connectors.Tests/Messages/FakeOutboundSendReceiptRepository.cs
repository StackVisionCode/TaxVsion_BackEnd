using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Domain.Sending;

namespace TaxVision.Connectors.Tests.Messages;

internal sealed class FakeOutboundSendReceiptRepository : IOutboundSendReceiptRepository
{
    public List<OutboundSendReceipt> Items { get; } = [];

    public Task<OutboundSendReceipt?> FindAsync(Guid tenantId, Guid accountId, string key, CancellationToken ct) =>
        Task.FromResult(Items.Find(r => r.TenantId == tenantId && r.AccountId == accountId && r.IdempotencyKey == key));

    public Task<int> CountAutomatedSinceAsync(Guid accountId, DateTime sinceUtc, CancellationToken ct) =>
        Task.FromResult(
            Items.Count(r =>
                r.AccountId == accountId
                && r.Automated
                && r.CreatedAtUtc >= sinceUtc
                && r.Status != OutboundSendReceiptStatus.Failed
            )
        );

    public Task AddAsync(OutboundSendReceipt receipt, CancellationToken ct)
    {
        Items.Add(receipt);
        return Task.CompletedTask;
    }

    public Task<int> PurgeOlderThanAsync(Guid accountId, DateTime cutoffUtc, CancellationToken ct) =>
        Task.FromResult(Items.RemoveAll(r => r.AccountId == accountId && r.CreatedAtUtc < cutoffUtc));
}
