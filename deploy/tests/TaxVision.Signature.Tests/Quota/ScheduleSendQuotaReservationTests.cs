using BuildingBlocks.Quotas;
using BuildingBlocks.TimeZones;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>Programar reserva una unidad en el período de la fecha programada; ejecutarse la confirma sin denegar.</summary>
public sealed class ScheduleSendQuotaReservationTests
{
    private static readonly DateTime Anchor = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Scheduling_reserves_in_the_period_of_the_scheduled_date()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        var at = DateTime.UtcNow.AddDays(45);

        var result = await harness.ScheduleAsync(request, at);

        Assert.True(result.IsSuccess);
        var period = PeriodOf(at);
        var operation = request.Id.ToString("D");
        Assert.Equal(period, harness.Ledger.PeriodOf(harness.Tenant, SignatureRequestQuota.Key, operation));
        Assert.Equal(1, harness.UsageOf(period).Reserved);
        // La reserva caduca después de la fecha de envío (fecha + margen).
        Assert.True(harness.Ledger.ExpiresAtOf(harness.Tenant, SignatureRequestQuota.Key, operation) > at);
    }

    [Fact]
    public async Task Scheduling_without_quota_in_enforce_is_denied_and_stays_a_draft()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 1);
        var at = DateTime.UtcNow.AddDays(2);
        harness.Ledger.Seed(harness.Tenant, SignatureRequestQuota.Key, PeriodOf(at), used: 1);
        var request = harness.Ready();

        var result = await harness.ScheduleAsync(request, at);

        Assert.True(result.IsFailure);
        Assert.Equal(SignatureQuotaErrors.ExceededCode, result.Error.Code);
        Assert.Equal(SignatureRequestStatus.Draft, request.Status);
    }

    [Fact]
    public async Task The_scheduled_send_confirms_its_reservation_and_never_fails_for_quota()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 1);
        var request = harness.Ready();
        var at = DateTime.UtcNow.AddDays(2);
        Assert.True((await harness.ScheduleAsync(request, at)).IsSuccess);
        // Otra solicitud ya gastó lo que quedaba del período: el programado no puede fallar.
        harness.Ledger.Seed(harness.Tenant, SignatureRequestQuota.Key, PeriodOf(at), used: 5);

        var sent = await harness.SendAsync(request);

        Assert.True(sent.IsSuccess);
        Assert.Equal(SignatureRequestStatus.InProgress, request.Status);
        var usage = harness.UsageOf(PeriodOf(at));
        Assert.Equal(6, usage.Used);
        Assert.Equal(0, usage.Reserved);
    }

    [Fact]
    public async Task A_scheduled_send_whose_reservation_is_gone_still_goes_out_and_counts()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 0);
        var request = harness.Ready();
        // Programada antes de la cuota: sin reserva.
        Assert.True(request.ScheduleSend(DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow).IsSuccess);

        var sent = await harness.SendAsync(request);

        Assert.True(sent.IsSuccess);
        Assert.Equal(
            QuotaReservationStatus.Committed,
            harness.Ledger.StatusOf(harness.Tenant, SignatureRequestQuota.Key, request.Id.ToString("D"))
        );
    }

    [Fact]
    public async Task Rescheduling_into_another_period_moves_the_reservation()
    {
        var harness = new SignatureQuotaHarness(limit: 10);
        var request = harness.Ready();
        var first = DateTime.UtcNow.AddDays(2);
        var second = first.AddDays(62);
        Assert.True((await harness.ScheduleAsync(request, first)).IsSuccess);

        var result = await harness.ScheduleAsync(request, second);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, harness.UsageOf(PeriodOf(first)).Reserved);
        Assert.Equal(1, harness.UsageOf(PeriodOf(second)).Reserved);
    }

    [Fact]
    public async Task Rescheduling_in_the_same_period_keeps_one_reservation()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 1);
        var request = harness.Ready();
        var at = DateTime.UtcNow.AddDays(2);
        Assert.True((await harness.ScheduleAsync(request, at)).IsSuccess);

        var result = await harness.ScheduleAsync(request, at.AddHours(1));

        Assert.True(result.IsSuccess);
        var periods = new[] { PeriodOf(at), PeriodOf(at.AddHours(1)) }.Distinct();
        Assert.Equal(1, periods.Sum(period => harness.UsageOf(period).Reserved));
    }

    private static string PeriodOf(DateTime atUtc) => UsagePeriod.MonthOf(atUtc, Anchor, ResolvedTimeZone.Utc).Key;
}
