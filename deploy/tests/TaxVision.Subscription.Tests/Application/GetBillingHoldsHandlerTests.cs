using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Listado global de oficinas con el cobro retenido, para la consola de plataforma.</summary>
public sealed class GetBillingHoldsHandlerTests
{
    [Fact]
    public async Task Lists_the_held_offices_with_their_page()
    {
        var hold = new BillingHoldResponse(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "enterprise",
            "Active",
            DateTime.UtcNow,
            null,
            4,
            ClosedWithTenant: false
        );
        var reader = new FakeBillingHoldReader([hold]);

        var page = (await GetBillingHoldsHandler.Handle(new GetBillingHoldsQuery(2, 10), reader, default)).Value;

        Assert.Equal([hold], page.Items);
        Assert.Equal((2, 10, 1), (page.Page, page.Size, page.TotalCount));
        Assert.Equal((2, 10), reader.Asked);
    }

    [Fact]
    public async Task An_out_of_range_page_falls_back_to_the_defaults()
    {
        var reader = new FakeBillingHoldReader([]);

        await GetBillingHoldsHandler.Handle(new GetBillingHoldsQuery(0, 500), reader, default);

        Assert.Equal((1, 20), reader.Asked);
    }

    private sealed class FakeBillingHoldReader(IReadOnlyList<BillingHoldResponse> items) : IBillingHoldReader
    {
        public (int Page, int PageSize) Asked { get; private set; }

        public Task<(IReadOnlyList<BillingHoldResponse> Items, int TotalCount)> ListAsync(
            int page,
            int pageSize,
            CancellationToken ct = default
        )
        {
            Asked = (page, pageSize);
            return Task.FromResult((items, items.Count));
        }
    }
}
