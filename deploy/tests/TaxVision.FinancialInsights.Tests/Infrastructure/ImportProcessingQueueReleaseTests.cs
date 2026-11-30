using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;
using TaxVision.FinancialInsights.Infrastructure.Processing;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Infrastructure;

/// <summary>
/// PB-14: un documento cuyo procesamiento con IA falla no consume cupo. PB-18: sin la clave en la foto rige el
/// valor de plataforma de <c>financial.documents_per_month</c> (200), no 10.
/// </summary>
public sealed class ImportProcessingQueueReleaseTests
{
    // Valor de plataforma de financial.documents_per_month en Subscription (FinancialInsightsEntitlementCatalog).
    private const int PlatformDocumentsPerMonth = 200;

    [Fact]
    public async Task A_failed_document_releases_its_reservation()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        var document = Guid.NewGuid();
        h.Db.AiProcessingReservations.Add(AiProcessingReservation.Create(tenant, document, "m", DateTime.UtcNow).Value);
        await h.Db.SaveChangesAsync();

        await new ImportProcessingQueue(h.Db).ReleaseAsync(tenant, document, CancellationToken.None);

        Assert.Empty(await h.Db.AiProcessingReservations.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_completed_reservation_is_kept()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        var document = Guid.NewGuid();
        var reservation = AiProcessingReservation.Create(tenant, document, "m", DateTime.UtcNow).Value;
        reservation.RecordUsage(10, 5);
        h.Db.AiProcessingReservations.Add(reservation);
        await h.Db.SaveChangesAsync();

        await new ImportProcessingQueue(h.Db).ReleaseAsync(tenant, document, CancellationToken.None);

        Assert.Single(await h.Db.AiProcessingReservations.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Releasing_only_touches_the_given_document()
    {
        var tenant = Guid.NewGuid();
        await using var h = new FinancialTestHarness(tenant);
        var failed = Guid.NewGuid();
        var other = Guid.NewGuid();
        h.Db.AiProcessingReservations.Add(AiProcessingReservation.Create(tenant, failed, "m", DateTime.UtcNow).Value);
        h.Db.AiProcessingReservations.Add(AiProcessingReservation.Create(tenant, other, "m", DateTime.UtcNow).Value);
        await h.Db.SaveChangesAsync();

        await new ImportProcessingQueue(h.Db).ReleaseAsync(tenant, failed, CancellationToken.None);

        var left = Assert.Single(await h.Db.AiProcessingReservations.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(other, left.ImportDocumentId);
    }

    [Fact]
    public void Without_the_key_the_platform_value_applies()
    {
        var plan = TenantEntitlementsProjection.Create(Guid.NewGuid(), "pro", 1, ["financial_insights"], null);

        Assert.Equal(
            PlatformDocumentsPerMonth,
            plan.MonthlyDocumentLimit(new FinancialProcessingOptions().MaxDocumentsPerTenantMonth)
        );
    }

    [Fact]
    public void The_configured_fallback_is_the_platform_value()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "TaxVision.slnx")))
            root = root.Parent;
        var settings = Path.Combine(
            root!.FullName,
            "src",
            "Services",
            "FinancialInsights",
            "TaxVision.FinancialInsights.Api",
            "appsettings.json"
        );
        var options = new ConfigurationBuilder()
            .AddJsonFile(settings)
            .Build()
            .GetSection(FinancialProcessingOptions.Section)
            .Get<FinancialProcessingOptions>()!;

        Assert.Equal(PlatformDocumentsPerMonth, options.MaxDocumentsPerTenantMonth);
    }
}
