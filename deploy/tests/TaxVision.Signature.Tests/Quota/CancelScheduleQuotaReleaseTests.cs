using BuildingBlocks.Quotas;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Cancelar un envío programado antes de ejecutarse devuelve su unidad.</summary>
public sealed class CancelScheduleQuotaReleaseTests
{
    [Fact]
    public async Task Unscheduling_releases_the_reservation()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        Assert.True((await harness.ScheduleAsync(request, DateTime.UtcNow.AddDays(2))).IsSuccess);

        var result = await harness.CancelScheduleAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            QuotaReservationStatus.Released,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
    }

    [Fact]
    public async Task Canceling_a_scheduled_request_releases_the_reservation()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        Assert.True((await harness.ScheduleAsync(request, DateTime.UtcNow.AddDays(2))).IsSuccess);

        var result = await harness.CancelAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            QuotaReservationStatus.Released,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
    }

    [Fact]
    public async Task A_released_unit_can_be_used_by_another_request()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 1);
        var scheduled = harness.Ready();
        var at = DateTime.UtcNow.AddMinutes(30);
        Assert.True((await harness.ScheduleAsync(scheduled, at)).IsSuccess);
        await harness.CancelScheduleAsync(scheduled);

        var result = await harness.ScheduleAsync(harness.Ready(), at);

        Assert.True(result.IsSuccess);
    }
}
