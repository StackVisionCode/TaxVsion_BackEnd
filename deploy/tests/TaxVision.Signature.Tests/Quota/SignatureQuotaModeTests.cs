using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// Interruptor de la política en la base: <c>Measure</c> cuenta y no deniega; <c>Off</c> no toca el libro.
/// </summary>
public sealed class SignatureQuotaModeTests
{
    [Fact]
    public void The_default_mode_is_measure()
    {
        Assert.Equal(SignatureQuotaMode.Measure, SignatureQuotaPolicy.CreateDefault(DateTime.UtcNow).Mode);
    }

    [Fact]
    public async Task The_quota_follows_the_policy_mode_without_a_new_deploy()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Measure, limit: 0);
        Assert.True((await harness.SendAsync(harness.Ready())).IsSuccess);

        harness.Mode.Value = SignatureQuotaMode.Enforce;
        var denied = await harness.SendAsync(harness.Ready());

        Assert.Equal("Signature.Quota.Exceeded", denied.Error.Code);
    }

    [Fact]
    public async Task Measure_counts_over_the_limit_and_records_what_it_would_have_denied()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Measure, limit: 0);
        var request = harness.Ready();

        var result = await harness.SendAsync(request, Guid.NewGuid());

        Assert.True(result.IsSuccess);
        Assert.Equal(SignatureRequestStatus.InProgress, request.Status);
        Assert.Equal(1, harness.CurrentUsage().Used);
        Assert.Contains(
            harness.Logger.Messages,
            message => message.Contains("would have been denied", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Off_never_calls_the_ledger()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Off, limit: 0);
        var request = harness.Ready();

        Assert.True((await harness.ScheduleAsync(request, DateTime.UtcNow.AddDays(1))).IsSuccess);
        Assert.True((await harness.CancelScheduleAsync(request)).IsSuccess);
        Assert.True((await harness.SendAsync(request)).IsSuccess);

        Assert.Equal(0, harness.Ledger.Calls);
    }

    [Fact]
    public async Task The_status_reports_used_remaining_and_reset()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 5);
        await harness.SendAsync(harness.Ready());

        var status = await harness.Quota().StatusAsync(harness.Tenant, CancellationToken.None);

        Assert.Equal("Limited", status.State);
        Assert.Equal(5, status.Limit);
        Assert.Equal(1, status.Used);
        Assert.Equal(4, status.Remaining);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), status.ResetsAtUtc);
        Assert.True(status.Enforced);
    }

    [Fact]
    public async Task Without_a_projected_plan_the_platform_value_is_unlimited()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce);

        var status = await harness.Quota().StatusAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Equal("Unlimited", status.State);
        Assert.Null(status.Limit);
        Assert.Null(status.Remaining);
    }
}
