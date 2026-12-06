using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Infrastructure.Platform;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>V2-F8-L12 contra SQL Server: agrupar por modelo y por código de fallo se traduce y cruza oficinas.</summary>
public sealed class FinancialPlatformOperationsReaderIntegrationTests
{
    [Fact]
    public async Task Reads_ai_usage_by_model_and_the_operations_summary()
    {
        var now = DateTime.UtcNow;
        var model = $"it-model-{Guid.NewGuid():N}"[..30];
        var tenant = Guid.NewGuid();
        await using (var db = FinancialInsightsIntegrationDatabase.NewContext())
        {
            var completed = AiProcessingReservation.Create(tenant, Guid.NewGuid(), model, now).Value;
            completed.RecordUsage(1_000, 500);
            db.AiProcessingReservations.AddRange(
                completed,
                AiProcessingReservation.Create(tenant, Guid.NewGuid(), model, now.AddHours(-2)).Value
            );
            // Dos versiones: el documento de hoy cae en la primera (la segunda rige mañana).
            db.AiModelPrices.AddRange(
                AiModelPrice.Create(model, 1m, 2m, "USD", now.AddDays(-1), null, now).Value,
                AiModelPrice.Create(model, 100m, 200m, "USD", now.AddDays(1), null, now).Value
            );
            var batch = ImportBatch.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()]).Value;
            var document = batch.Documents[0].Id;
            batch.MarkDocumentReady(document);
            batch.StartProcessing(document);
            batch.FailDocument(document, "ProcessingError");
            db.ImportBatches.Add(batch);
            await db.SaveChangesAsync();
        }

        await using (var db = FinancialInsightsIntegrationDatabase.NewContext())
        {
            var reader = new FinancialPlatformOperationsReader(db, TimeProvider.System);
            var usage = await reader.ListAiUsageAsync(now.AddMinutes(-5), now.AddMinutes(5), default);
            var summary = await reader.GetOperationsSummaryAsync(default);

            var row = Assert.Single(usage, u => u.Model == model);
            Assert.Equal(
                (1, 1_000L, 500L, 0.002m),
                (row.Documents, row.InputTokens, row.OutputTokens, row.EstimatedCostUsd)
            );
            Assert.True(summary.ExpiredReservations >= 1);
            Assert.Contains(summary.FailedByReason, r => r.Code == "ProcessingError" && r.Count >= 1);
        }
    }

    [Fact]
    public async Task The_migration_seeds_the_price_of_the_model_in_use()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();

        var seeded = await db
            .AiModelPrices.AsNoTracking()
            .SingleAsync(p => p.Model == "gpt-5.4-mini" && p.UpdatedByUserId == null);

        Assert.Equal((0.75m, 4.5m, "USD"), (seeded.InputPerMillion, seeded.OutputPerMillion, seeded.Currency));
    }
}
