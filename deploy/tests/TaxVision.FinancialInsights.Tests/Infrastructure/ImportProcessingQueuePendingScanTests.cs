using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Infrastructure.Processing;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Infrastructure;

/// <summary>El barrido solo mira documentos que llevan rato esperando el escaneo, del más viejo al más nuevo.</summary>
public sealed class ImportProcessingQueuePendingScanTests
{
    [Fact]
    public async Task Lists_only_documents_waiting_for_the_scan_longer_than_the_threshold()
    {
        var tenant = Guid.NewGuid();
        var customer = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        var now = DateTime.UtcNow;
        async Task<ImportDocument> Document(TimeSpan age, bool ready = false)
        {
            var batch = ImportBatch.Create(tenant, customer, Guid.NewGuid(), [Guid.NewGuid()]).Value;
            if (ready)
                batch.MarkDocumentReady(batch.Documents[0].Id);
            Assert.True(await h.Batches.TryAddAsync(batch, CancellationToken.None));
            h.Db.Entry(batch.Documents[0]).Property(d => d.UpdatedAtUtc).CurrentValue = now - age;
            await h.Db.SaveChangesAsync();
            return batch.Documents[0];
        }
        var old = await Document(TimeSpan.FromHours(30));
        var stale = await Document(TimeSpan.FromMinutes(20));
        await Document(TimeSpan.FromMinutes(2));
        await Document(TimeSpan.FromHours(3), ready: true);

        var pending = await new ImportProcessingQueue(h.Db).ListAwaitingScanAsync(
            now.AddMinutes(-15),
            10,
            CancellationToken.None
        );

        Assert.Equal([old.Id, stale.Id], pending.Select(p => p.DocumentId).ToArray());
        Assert.Equal(old.FileId, pending[0].FileId);
        Assert.Equal(customer, pending[0].CustomerId);
        Assert.Equal(tenant, pending[0].TenantId);
        Assert.Equal(now.AddHours(-30), pending[0].WaitingSinceUtc);
    }
}
