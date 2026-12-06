using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.TenantPayments;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Tests.TestDoubles;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>Listado de cobros a clientes: tope de página 100 y total; GMV por mes.</summary>
public sealed class SearchTenantPaymentsAdminTests
{
    private readonly PaymentClientDbContext _db = InMemoryPaymentClient.CreateDb(Guid.NewGuid().ToString());

    [Fact]
    public async Task Caps_page_size()
    {
        var reader = new CapturingReader();

        var result = await SearchTenantPaymentsAdminHandler.Handle(
            new SearchTenantPaymentsAdminQuery(null, null, null, null, 1, 1000),
            reader,
            _db,
            InMemoryPaymentClient.RecordingBus([]),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(SearchTenantPaymentsAdminHandler.MaxPageSize, reader.RequestedPageSize);
        Assert.Equal(100, result.Value.Size);
        Assert.Equal(321, result.Value.TotalCount);
    }

    [Fact]
    public async Task Export_keeps_its_own_cap()
    {
        var reader = new CapturingReader();

        await SearchTenantPaymentsAdminHandler.Handle(
            new SearchTenantPaymentsAdminQuery(null, null, null, null, 1, 9000, IsExport: true),
            reader,
            _db,
            InMemoryPaymentClient.RecordingBus([]),
            CancellationToken.None
        );

        Assert.Equal(SearchTenantPaymentsAdminHandler.MaxExportRows, reader.RequestedPageSize);
    }

    [Fact]
    public async Task Stats_reject_ranges_over_a_year()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var result = await GetClientPaymentsStatsHandler.Handle(
            new GetClientPaymentsStatsQuery(from, from.AddDays(400)),
            new CapturingReader(),
            CancellationToken.None
        );

        Assert.Equal("ClientPaymentsStats.InvalidRange", result.Error.Code);
    }

    [Fact]
    public async Task Stats_return_gmv_and_platform_fee_by_month()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var reader = new CapturingReader { Months = [new ClientPaymentsMonth(2026, 1, "USD", 50_000, 1_500, 12, 2)] };

        var result = await GetClientPaymentsStatsHandler.Handle(
            new GetClientPaymentsStatsQuery(from, from.AddMonths(1)),
            reader,
            CancellationToken.None
        );

        var month = Assert.Single(result.Value.Months);
        Assert.Equal(50_000, month.GmvCents);
        Assert.Equal(1_500, month.PlatformFeeCents);
    }

    private sealed class CapturingReader : ITenantPaymentAdminReader
    {
        public IReadOnlyList<ClientPaymentsMonth> Months { get; init; } = [];
        public int? RequestedPageSize { get; private set; }

        public Task<(IReadOnlyList<TenantPayment> Items, int TotalCount)> SearchAsync(
            Guid? tenantId,
            PaymentStatus? status,
            DateTime? from,
            DateTime? to,
            int page,
            int pageSize,
            CancellationToken ct = default
        )
        {
            RequestedPageSize = pageSize;
            return Task.FromResult<(IReadOnlyList<TenantPayment>, int)>(([], 321));
        }

        public Task<IReadOnlyList<ClientPaymentsMonth>> GmvByMonthAsync(
            DateTime fromUtc,
            DateTime toUtc,
            CancellationToken ct = default
        ) => Task.FromResult(Months);
    }
}
