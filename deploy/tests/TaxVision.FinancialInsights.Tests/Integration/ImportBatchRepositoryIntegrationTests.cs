using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;
using TaxVision.FinancialInsights.Infrastructure.Processing;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>Las búsquedas de duplicados contra SQL Server real: contenido ya importado y periodos solapados.</summary>
public sealed class ImportBatchRepositoryIntegrationTests : IAsyncLifetime
{
    private static readonly string Hash = new('a', 64);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await db.ImportDocuments.IgnoreQueryFilters().Where(d => d.TenantId == _tenant).ExecuteDeleteAsync();
        await db.ImportBatches.IgnoreQueryFilters().Where(b => b.TenantId == _tenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Content_is_held_only_by_live_documents_of_the_same_client()
    {
        var live = await Seed(_customer, Hash);
        var failed = await Seed(
            _customer,
            new string('b', 64),
            d => d.FailDocument(d.Documents[0].Id, "ProcessingError")
        );
        await Seed(_other, new string('c', 64));
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var repository = new ImportBatchRepository(db);

        Task<bool> Held(Guid customer, string hash, Guid? except = null) =>
            repository.HoldsContentAsync(_tenant, customer, [hash, new string('f', 64)], except);

        Assert.True(await Held(_customer, Hash));
        // El propio documento no cuenta: así un aviso repetido del escaneo no lo rechaza.
        Assert.False(await Held(_customer, Hash, live.Documents[0].FileId));
        Assert.False(await Held(_other, Hash));
        Assert.False(await Held(_customer, failed.Documents[0].ContentHash!));
        Assert.False(await Held(_customer, new string('c', 64)));
        Assert.False(await repository.HoldsContentAsync(Guid.NewGuid(), _customer, [Hash], null));
    }

    [Fact]
    public async Task A_statement_overlaps_only_another_of_the_same_account_and_client()
    {
        var january = await Seed(
            _customer,
            Hash,
            b =>
                b.CompleteDocument(
                    b.Documents[0].Id,
                    false,
                    StatementDetails.Create("Chase", "6789", "checking", new(2026, 1, 1), new(2026, 1, 31))
                )
        );
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var repository = new ImportBatchRepository(db);

        Task<bool> Overlaps(Guid customer, string account, DateOnly start, DateOnly end, Guid? document = null) =>
            repository.AnyOverlappingStatementAsync(_tenant, customer, document ?? Guid.NewGuid(), account, start, end);

        Assert.True(await Overlaps(_customer, "6789", new(2026, 1, 15), new(2026, 2, 14)));
        Assert.True(await Overlaps(_customer, "6789", new(2025, 12, 20), new(2026, 1, 2)));
        // Un estado que empieza el día en que termina el anterior no se solapa.
        Assert.False(await Overlaps(_customer, "6789", new(2026, 1, 31), new(2026, 2, 28)));
        Assert.False(await Overlaps(_customer, "4321", new(2026, 1, 15), new(2026, 2, 14)));
        Assert.False(await Overlaps(_other, "6789", new(2026, 1, 15), new(2026, 2, 14)));
        Assert.False(await Overlaps(_customer, "6789", new(2026, 1, 1), new(2026, 1, 31), january.Documents[0].Id));
    }

    [Fact]
    public async Task The_queue_lists_documents_that_have_waited_long_for_the_scan()
    {
        Guid waiting;
        await using (var seed = FinancialInsightsIntegrationDatabase.NewContext())
        {
            var batch = ImportBatch.Create(_tenant, _customer, Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]).Value;
            batch.MarkDocumentReady(batch.Documents[1].Id);
            seed.ImportBatches.Add(batch);
            await seed.SaveChangesAsync();
            waiting = batch.Documents[0].Id;
            await seed
                .ImportDocuments.IgnoreQueryFilters()
                .Where(d => d.TenantId == _tenant)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.UpdatedAtUtc, DateTime.UtcNow.AddHours(-2)));
        }
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var queue = new ImportProcessingQueue(db);

        var old = await queue.ListAwaitingScanAsync(DateTime.UtcNow.AddMinutes(-15), 1000, CancellationToken.None);
        var none = await queue.ListAwaitingScanAsync(DateTime.UtcNow.AddHours(-3), 1000, CancellationToken.None);

        // Solo el que sigue esperando; el otro documento del lote ya está listo.
        var mine = Assert.Single(old, p => p.TenantId == _tenant);
        Assert.Equal(waiting, mine.DocumentId);
        Assert.Equal(_customer, mine.CustomerId);
        Assert.DoesNotContain(none, p => p.TenantId == _tenant);
    }

    private async Task<ImportBatch> Seed(Guid customer, string hash, Action<ImportBatch>? then = null)
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var batch = ImportBatch.Create(_tenant, customer, Guid.NewGuid(), [Guid.NewGuid()]).Value;
        batch.MarkFileReady(batch.Documents[0].FileId, hash);
        if (then is not null)
        {
            batch.StartProcessing(batch.Documents[0].Id);
            then(batch);
        }
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync();
        return batch;
    }
}
