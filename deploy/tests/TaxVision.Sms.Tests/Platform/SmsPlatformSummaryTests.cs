using System.Text.Json;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Platform;

namespace TaxVision.Sms.Tests.Platform;

/// <summary>
/// V2-F8-L08: SMS de sistema y por oficina para la consola: envíos, fallidos, cobrados y bajas en conteo. Nunca
/// números, cuerpos ni nombres.
/// </summary>
public sealed class SmsPlatformSummaryTests
{
    private const string Phone = "+18095551234";
    private const string Body = "Your signature code is 482913";
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeProvider Clock = new FixedClock(Now);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private static SmsDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenant()
        );

    private static SmsMessage Message(
        Guid tenantId,
        string? source,
        Guid? sentBy = null,
        bool charged = false,
        DateTime? createdAt = null
    ) =>
        SmsMessage
            .Create(
                tenantId,
                Guid.NewGuid(),
                PhoneE164.Create(Phone).Value,
                SmsBody.Create(Body).Value,
                Guid.NewGuid().ToString("N"),
                "corr",
                Guid.NewGuid(),
                "fake",
                source,
                [],
                createdAt ?? Now.AddDays(-1),
                recipientName: "Jane Customer",
                walletCharged: charged,
                sentByUserId: sentBy
            )
            .Value;

    private static async Task<(SmsDbContext Db, Guid Busy, Guid Quiet)> SeedAsync()
    {
        var db = NewDb();
        var busy = Guid.NewGuid();
        var quiet = Guid.NewGuid();

        var system = Message(busy, "signature.otp");
        system.MarkAccepted("pm-1", Now);
        system.MarkDelivered(Now);
        var staff = Message(busy, "crm-sms", sentBy: Guid.NewGuid(), charged: true);
        staff.MarkFailed(Now, "30003", $"Unreachable {Phone}");
        var campaign = Message(busy, "campaign:abc");
        campaign.MarkUndeliverable(Now, "21211", "invalid");
        var quietOne = Message(quiet, "crm-sms", sentBy: Guid.NewGuid(), charged: true);
        quietOne.MarkAccepted("pm-2", Now);
        var old = Message(quiet, "crm-sms", sentBy: Guid.NewGuid(), createdAt: Now.AddDays(-90));

        var optedOut = SmsOptOut.CreateSubscribed(busy, Guid.NewGuid(), PhoneE164.Create(Phone).Value, Now);
        optedOut.OptOut("STOP", Now);

        db.SmsMessages.AddRange(system, staff, campaign, quietOne, old);
        db.SmsOptOuts.Add(optedOut);
        await db.SaveChangesAsync();
        return (db, busy, quiet);
    }

    [Fact]
    public async Task Has_no_phone_numbers()
    {
        var (db, busy, _) = await SeedAsync();
        await using var _db = db;

        var platform = await GetSmsPlatformSummaryHandler.Handle(
            new GetSmsPlatformSummaryQuery(),
            new SmsPlatformReadService(db),
            Clock,
            CancellationToken.None
        );
        var tenant = await GetTenantSmsSummaryHandler.Handle(
            new GetTenantSmsSummaryQuery(busy),
            new SmsPlatformReadService(db),
            Clock,
            CancellationToken.None
        );

        foreach (var json in new[] { JsonSerializer.Serialize(platform), JsonSerializer.Serialize(tenant) })
        {
            Assert.DoesNotContain("8095551234", json);
            Assert.DoesNotContain("482913", json);
            Assert.DoesNotContain("Jane Customer", json);
        }

        string[] forbidden = ["To", "Phone", "PhoneE164", "Body", "RecipientName", "CustomerId", "FailureReason"];
        foreach (var dto in new[] { typeof(SmsCounts), typeof(TenantSmsUsage), typeof(SmsPlatformSummary) })
            Assert.DoesNotContain(dto.GetProperties(), p => forbidden.Contains(p.Name));
    }

    [Fact]
    public async Task Counts_sends_failures_origin_and_opt_outs()
    {
        var (db, busy, quiet) = await SeedAsync();
        await using var _db = db;

        var summary = await GetSmsPlatformSummaryHandler.Handle(
            new GetSmsPlatformSummaryQuery(),
            new SmsPlatformReadService(db),
            Clock,
            CancellationToken.None
        );

        Assert.Equal(4, summary.Totals.Total);
        Assert.Equal(1, summary.Totals.Delivered);
        Assert.Equal(1, summary.Totals.Accepted);
        Assert.Equal(1, summary.Totals.Failed);
        Assert.Equal(1, summary.Totals.Undeliverable);
        Assert.Equal(1, summary.Totals.System);
        Assert.Equal(2, summary.Totals.Staff);
        Assert.Equal(1, summary.Totals.Campaign);
        Assert.Equal(2, summary.Totals.ChargedToWallet);
        Assert.Equal(1, summary.OptOuts);

        Assert.Equal(busy, summary.Tenants[0].TenantId);
        Assert.Equal(1, summary.Tenants[0].OptOuts);
        var quietRow = Assert.Single(summary.Tenants, t => t.TenantId == quiet);
        Assert.Equal(1, quietRow.Counts.Total);
    }

    [Fact]
    public async Task Tenant_summary_counts_only_its_office()
    {
        var (db, _, quiet) = await SeedAsync();
        await using var _db = db;

        var summary = await GetTenantSmsSummaryHandler.Handle(
            new GetTenantSmsSummaryQuery(quiet),
            new SmsPlatformReadService(db),
            Clock,
            CancellationToken.None
        );

        Assert.Equal(quiet, summary.TenantId);
        Assert.Equal(1, summary.Counts.Total);
        Assert.Equal(1, summary.Counts.Staff);
        Assert.Equal(0, summary.OptOuts);
    }
}
