using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.FinancialInsights.Api.Controllers;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Infrastructure.Platform;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>V2-F8-L12: OCR fallidos, reservas caducadas, tokens y coste por modelo. Solo metadatos.</summary>
public sealed class AiUsageQueryTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task Reports_tokens_by_model()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        h.Db.AiProcessingReservations.AddRange(
            Completed(tenant, "gpt-a", 100, 50),
            Completed(Guid.NewGuid(), "gpt-a", 200, 25),
            Completed(tenant, "gpt-b", 10, 5),
            // Sin uso registrado: no cuenta tokens.
            AiProcessingReservation.Create(tenant, Guid.NewGuid(), "gpt-a", Now).Value
        );
        h.Db.AiModelPrices.Add(AiModelPrice.Create("gpt-a", 1m, 2m, "USD", Now.AddDays(-30), null, Now).Value);
        await h.Db.SaveChangesAsync();

        var result = await GetAiUsageHandler.Handle(
            new GetAiUsageQuery(Now.AddDays(-1), Now.AddDays(1)),
            Reader(h),
            default
        );

        Assert.True(result.IsSuccess);
        var a = result.Value.Models.Single(m => m.Model == "gpt-a");
        Assert.Equal((2, 300L, 75L), (a.Documents, a.InputTokens, a.OutputTokens));
        // 300 × 1 USD + 75 × 2 USD por millón.
        Assert.Equal(0.00045m, a.EstimatedCostUsd);
        // Sin precio configurado el coste queda desconocido.
        Assert.Null(result.Value.Models.Single(m => m.Model == "gpt-b").EstimatedCostUsd);
        AssertMetadataOnly(typeof(AiModelUsage));
    }

    [Fact]
    public async Task Rejects_an_inverted_or_too_long_window()
    {
        await using var h = new FinancialTestHarness(Guid.NewGuid());

        var inverted = await GetAiUsageHandler.Handle(new GetAiUsageQuery(Now, Now.AddDays(-1)), Reader(h), default);
        var tooLong = await GetAiUsageHandler.Handle(new GetAiUsageQuery(Now.AddDays(-400), Now), Reader(h), default);

        Assert.Equal("FinancialUsage.InvalidRange", inverted.Error.Code);
        Assert.Equal("FinancialUsage.InvalidRange", tooLong.Error.Code);
    }

    [Fact]
    public async Task Operations_count_failed_ocr_stuck_and_expired_reservations()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        var batch = ImportBatch
            .Create(tenant, Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()])
            .Value;
        var (failed, stuck, review) = (batch.Documents[0].Id, batch.Documents[1].Id, batch.Documents[2].Id);
        foreach (var id in new[] { failed, stuck, review })
        {
            batch.MarkDocumentReady(id);
            batch.StartProcessing(id);
        }
        batch.FailDocument(failed, "ProcessingError");
        batch.HoldDocumentForReview(review, "NoReadableContent");
        h.Db.ImportBatches.Add(batch);
        // Reservada hace 40 minutos y nunca completada: caducada.
        h.Db.AiProcessingReservations.Add(
            AiProcessingReservation.Create(tenant, stuck, "gpt-a", Now.AddMinutes(-40)).Value
        );
        h.Db.AiProcessingReservations.Add(Completed(tenant, "gpt-a", 1, 1));
        await h.Db.SaveChangesAsync();

        // Media hora después el documento en proceso ya cuenta como atascado.
        var summary = await GetFinancialOperationsSummaryHandler.Handle(
            new GetFinancialOperationsSummaryQuery(),
            Reader(h, Now.AddMinutes(31)),
            default
        );

        Assert.Equal(
            (1, 1, 1, 1),
            (summary.Failed, summary.NeedsReview, summary.StuckProcessing, summary.ExpiredReservations)
        );
        Assert.Equal(("ProcessingError", 1), (summary.FailedByReason[0].Code, summary.FailedByReason[0].Count));
        Assert.Equal(("NoReadableContent", 1), (summary.ReviewByReason[0].Code, summary.ReviewByReason[0].Count));
        AssertMetadataOnly(typeof(FinancialOperationsSummaryResponse));
    }

    [Fact]
    public void Operations_require_system_health_read() =>
        Assert.Equal([PlatformPermissions.SystemHealthRead], Permissions(nameof(FinancialAdminController.Operations)));

    [Fact]
    public void Ai_usage_requires_usage_global_read() =>
        Assert.Equal([PlatformPermissions.UsageGlobalRead], Permissions(nameof(FinancialAdminController.AiUsage)));

    private static AiProcessingReservation Completed(Guid tenant, string model, int input, int output)
    {
        var reservation = AiProcessingReservation.Create(tenant, Guid.NewGuid(), model, Now).Value;
        reservation.RecordUsage(input, output);
        return reservation;
    }

    private static FinancialPlatformOperationsReader Reader(FinancialTestHarness h, DateTime? now = null) =>
        new(h.Db, new FixedClock(now ?? Now));

    // Ni archivo, ni cliente, ni contenido del documento.
    private static void AssertMetadataOnly(Type type)
    {
        string[] forbidden = ["file", "customer", "client", "name", "description", "amount", "movement", "text"];
        Assert.All(
            type.GetProperties(),
            p => Assert.DoesNotContain(forbidden, f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
        );
    }

    private static string[] Permissions(string action) =>
        typeof(FinancialAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(FinancialAdminController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }
}
