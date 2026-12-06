using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Platform;

namespace TaxVision.Sms.Tests.Integration;

/// <summary>V2-F8-L08 en SQL Server: los conteos por estado, origen y bajas se traducen a una consulta agrupada.</summary>
public sealed class SmsPlatformReadServiceIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly string _connectionString = SmsIntegrationDatabase.ConnectionString;

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private SmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer(_connectionString).Options, new NoTenant());

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.SmsOptOuts.IgnoreQueryFilters().Where(o => o.TenantId == _tenant).ExecuteDeleteAsync();
        await db.SmsMessages.IgnoreQueryFilters().Where(m => m.TenantId == _tenant).ExecuteDeleteAsync();
    }

    private SmsMessage Message(
        string source,
        Guid? sentBy = null,
        bool charged = false,
        string body = "hola",
        decimal? pricePerSegmentUsd = null
    ) =>
        SmsMessage
            .Create(
                _tenant,
                Guid.NewGuid(),
                PhoneE164.Create("+1555010" + Random.Shared.Next(1000, 9999)).Value,
                SmsBody.Create(body).Value,
                Guid.NewGuid().ToString("N"),
                "corr",
                Guid.NewGuid(),
                "fake",
                source,
                [],
                Now.AddHours(-3),
                walletCharged: charged,
                sentByUserId: sentBy,
                pricePerSegmentUsd: pricePerSegmentUsd
            )
            .Value;

    [Fact(Timeout = 120_000)]
    public async Task Counts_by_status_origin_and_opt_outs()
    {
        await using (var seed = NewContext())
        {
            var system = Message("signature.otp");
            system.MarkAccepted("pm-1", Now);
            var staff = Message("crm-sms", Guid.NewGuid(), charged: true);
            staff.MarkFailed(Now, "30003", "unreachable");
            var campaign = Message("campaign:abc");
            var optOut = SmsOptOut.CreateSubscribed(
                _tenant,
                Guid.NewGuid(),
                PhoneE164.Create("+15550109999").Value,
                Now
            );
            optOut.OptOut("STOP", Now);
            seed.SmsMessages.AddRange(system, staff, campaign);
            seed.SmsOptOuts.Add(optOut);
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var reader = new SmsPlatformReadService(db);
        var summary = await reader.GetTenantSummaryAsync(_tenant, Now.AddDays(-1), Now, CancellationToken.None);
        var platform = await reader.GetPlatformSummaryAsync(Now.AddDays(-1), Now, 200, CancellationToken.None);

        Assert.Equal(
            (3, 1, 1, 1),
            (summary.Counts.Total, summary.Counts.Accepted, summary.Counts.Failed, summary.Counts.Pending)
        );
        Assert.Equal(
            (1, 1, 1, 1),
            (summary.Counts.System, summary.Counts.Staff, summary.Counts.Campaign, summary.Counts.ChargedToWallet)
        );
        Assert.Equal(1, summary.OptOuts);
        Assert.True(platform.Totals.Total >= 3);
    }

    [Fact(Timeout = 120_000)]
    public async Task Segments_and_costs_are_summed_in_sql_and_the_migration_seeds_the_base_rate()
    {
        await using (var seed = NewContext())
        {
            var sent = Message("crm-sms", body: new string('a', 161), pricePerSegmentUsd: 0.0083m);
            sent.MarkAccepted("pm-cost-1", Now);
            sent.RecordProviderCost(-0.0200m, "USD", Now);
            var suppressed = Message("crm-sms", pricePerSegmentUsd: 0.0083m);
            suppressed.MarkSuppressed("STOP", Now);
            seed.SmsMessages.AddRange(sent, suppressed);
            await seed.SaveChangesAsync();
        }

        await using var db = NewContext();
        var summary = await new SmsPlatformReadService(db).GetTenantSummaryAsync(
            _tenant,
            Now.AddDays(-1),
            Now,
            CancellationToken.None
        );

        Assert.Equal(
            (2, 0.0166m, 0.02m),
            (summary.Counts.Segments, summary.Counts.EstimatedCostUsd, summary.Counts.ActualCostUsd)
        );
        Assert.True(await db.SmsRates.AnyAsync(r => r.DestinationPrefix == "*" && r.PricePerSegmentUsd > 0));
    }
}
