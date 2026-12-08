using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.TenantPayments;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Integration;

/// <summary>
/// Lecturas de la consola contra el SQL Server local: total y página del listado, y GMV con fee por mes.
/// Usa un año lejano (2003) para no mezclarse con datos locales.
/// </summary>
public sealed class TenantPaymentAdminReaderIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime February = new(2003, 2, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YearStart = new(2003, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime YearEnd = new(2004, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        await db.Set<TenantPaymentAttempt>()
            .IgnoreQueryFilters()
            .Where(a => a.TenantId == _tenantId)
            .ExecuteDeleteAsync();
        await db.TenantPayments.IgnoreQueryFilters().Where(p => p.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Reads_total_and_gmv_with_platform_fee_from_sql()
    {
        var paid = Pending();
        Assert.True(
            paid.MarkProcessingViaConnect(
                $"ch_reader_{Guid.NewGuid():N}",
                SplitPaymentBreakdown.Create(4_700, 300, null).Value,
                "processing",
                null,
                Guid.Empty,
                February
            ).IsSuccess
        );
        Assert.True(paid.MarkSucceeded(February, Guid.Empty).IsSuccess);

        var failed = Pending();
        Assert.True(
            failed.MarkFailed("card_declined", "raw provider text", false, null, Guid.Empty, February).IsSuccess
        );

        await using (var write = PaymentClientTestDatabase.NewContext(_tenantId))
        {
            write.TenantPayments.AddRange(paid, failed);
            await write.SaveChangesAsync();
        }

        await using var read = PaymentClientTestDatabase.NewContext(_tenantId);
        var reader = new TenantPaymentAdminReader(read);

        var (items, total) = await reader.SearchAsync(_tenantId, null, null, null, page: 1, pageSize: 1);
        Assert.Equal(2, total);
        Assert.Single(items);

        var months = await reader.GmvByMonthAsync(YearStart, YearEnd);
        var february = Assert.Single(months, m => m is { Year: 2003, Month: 2, Currency: "USD" });
        Assert.True(february.GmvCents >= 5_000);
        Assert.True(february.PlatformFeeCents >= 300);
        Assert.True(february.Payments >= 1);
        Assert.True(february.Failed >= 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(OfficePaymentSetup.None)]
    [InlineData(OfficePaymentSetup.Incomplete)]
    [InlineData(OfficePaymentSetup.Ready)]
    public async Task Office_payment_providers_translate_to_sql(OfficePaymentSetup? setup)
    {
        await using var read = PaymentClientTestDatabase.NewContext(_tenantId);

        var (items, total) = await new OfficePaymentProvidersReader(read).ListAsync(null, setup, page: 1, pageSize: 5);

        Assert.True(total >= items.Count);
        Assert.All(items, office => Assert.True(setup is null || office.Setup == setup.ToString()));
    }

    private TenantPayment Pending() =>
        TenantPayment
            .Create(
                _tenantId,
                IdempotencyKey.Create($"reader-{Guid.NewGuid():N}").Value,
                Money.Create(5_000, "USD").Value,
                null,
                PaymentPurpose.Create(PaymentPurposeKind.Other, "reader").Value,
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("ACME TAX SVC").Value,
                Guid.Empty,
                February
            )
            .Value;
}
