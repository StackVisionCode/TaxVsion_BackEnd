using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Infrastructure.FreeChannels;
using TaxVision.Campaigns.Infrastructure.Jobs;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Tests.Fakes;
using Wolverine;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// CMP-014/015 en SQL Server con el libro común: dos aperturas por la última unidad (una gana), la apertura revertida
/// no deja reserva y un cierre repetido confirma una sola vez.
/// </summary>
public sealed class FreeChannelQuotaIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CampaignsTestDatabase.ExecuteAsync(
            "DELETE FROM QuotaReservations WHERE TenantId = @t; DELETE FROM QuotaCounters WHERE TenantId = @t;",
            ("@t", _tenantId)
        );
    }

    [Fact]
    public async Task Two_openings_for_the_last_unit_only_one_wins()
    {
        var lastUnit = FreeChannelEntitlements.Platform with { PushRecipients = 1 };
        await using var first = CampaignsTestDatabase.NewContext(_tenantId);
        await using var second = CampaignsTestDatabase.NewContext(_tenantId);

        var results = await Task.WhenAll(
            Quota(first, lastUnit).ReserveAsync(Run(1), manual: true, CancellationToken.None),
            Quota(second, lastUnit).ReserveAsync(Run(1), manual: true, CancellationToken.None)
        );

        Assert.Single(results, result => result.IsSuccess);
        Assert.Single(results, result => result.IsFailure && result.Error.Code == "Campaign.Quota.Exceeded");
        Assert.Equal(1, await ReservedAsync());
    }

    [Fact]
    public async Task A_rolled_back_opening_leaves_no_reservation()
    {
        await using var db = CampaignsTestDatabase.NewContext(_tenantId);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var reserved = await Quota(db).ReserveAsync(Run(3), manual: true, CancellationToken.None);
            Assert.True(reserved.IsSuccess);
            await transaction.RollbackAsync();
        }

        Assert.Equal(
            0,
            await CampaignsTestDatabase.ScalarAsync(
                "SELECT COUNT(*) FROM QuotaReservations WHERE TenantId = @t",
                ("@t", _tenantId)
            )
        );
    }

    [Fact]
    public async Task A_repeated_close_commits_the_accepted_units_once()
    {
        await using var db = CampaignsTestDatabase.NewContext(_tenantId);
        var quota = Quota(db);
        var run = Run(10);
        await quota.ReserveAsync(run, manual: true, CancellationToken.None);
        var accepted = new Dictionary<CampaignChannel, int> { [CampaignChannel.Push] = 8 };

        await quota.CommitAsync(_tenantId, run.Id, accepted, CancellationToken.None);
        await quota.CommitAsync(_tenantId, run.Id, accepted, CancellationToken.None);

        Assert.Equal(
            8,
            await CampaignsTestDatabase.ScalarAsync(
                "SELECT SUM(Used) FROM QuotaCounters WHERE TenantId = @t",
                ("@t", _tenantId)
            )
        );
        Assert.Equal(0, await ReservedAsync());
    }

    /// <summary>Un run atascado (nunca cierra): pasada la ventana, el barrido libera su reserva y republica el uso.</summary>
    [Fact]
    public async Task The_run_sweep_expires_a_stuck_reservation_and_republishes_the_usage()
    {
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var fourDaysAgo = new FixedClock(DateTime.UtcNow.AddDays(-4));
            var reserved = await Quota(db, clock: fourDaysAgo)
                .ReserveAsync(Run(5), manual: true, CancellationToken.None);
            Assert.True(reserved.IsSuccess);
        }
        var republished = new List<Guid>();
        var bus = new FakeMessageBus
        {
            OnInvoke = message =>
            {
                republished.Add(((RepublishFreeChannelUsageCommand)message).TenantId);
                return Task.FromResult<object?>(null);
            },
        };

        await SweepJob(bus).ExpireFreeChannelReservationsAsync(batchSize: 500, CancellationToken.None);

        Assert.Equal(0, await ReservedAsync());
        Assert.Equal(
            1,
            await CampaignsTestDatabase.ScalarAsync(
                "SELECT COUNT(*) FROM QuotaReservations WHERE TenantId = @t AND Status = 'Expired'",
                ("@t", _tenantId)
            )
        );
        Assert.Contains(_tenantId, republished);
    }

    /// <summary>
    /// Run retomado después de vencida su reserva: vuelve a reservar con el mismo <c>OperationId</c>. Sin cuota no pasa;
    /// con lugar de nuevo, reserva.
    /// </summary>
    [Fact]
    public async Task A_resumed_run_reserves_again_with_the_same_operation_only_if_there_is_room()
    {
        var five = FreeChannelEntitlements.Platform with { PushRecipients = 5 };
        var stuck = Run(3);
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
            await Quota(db, five, new FixedClock(DateTime.UtcNow.AddDays(-4)))
                .ReserveAsync(stuck, manual: true, CancellationToken.None);
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
            await new QuotaLedger(db).ExpireAsync(DateTime.UtcNow, 500);
        var other = Run(4);
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
            Assert.True((await Quota(db, five).ReserveAsync(other, manual: true, CancellationToken.None)).IsSuccess);

        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var full = await Dispatcher(db, five).EnsureQuotaAsync(stuck, CancellationToken.None);
            Assert.Equal("Campaign.Quota.Exceeded", full.Error.Code);

            await new QuotaLedger(db).ReleaseAsync(
                _tenantId,
                FreeChannelEntitlementKeys.PushRecipientsPerPeriod,
                FreeChannelQuota.OperationIdFor(other.Id, CampaignChannel.Push)
            );
            var room = await Dispatcher(db, five).EnsureQuotaAsync(stuck, CancellationToken.None);
            Assert.True(room.IsSuccess);
        }

        Assert.Equal(3, await ReservedAsync());
        Assert.Equal(
            "Reserved",
            await CampaignsTestDatabase.ScalarStringAsync(
                "SELECT Status FROM QuotaReservations WHERE TenantId = @t AND OperationId = @o",
                ("@t", _tenantId),
                ("@o", FreeChannelQuota.OperationIdFor(stuck.Id, CampaignChannel.Push))
            )
        );
    }

    // El paso del retome que reserva otra vez antes de despachar.
    private static TaxVision.Campaigns.Application.Runs.Commands.CampaignRunDispatcher Dispatcher(
        CampaignsDbContext db,
        FreeChannelEntitlements entitlements
    ) =>
        new(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(FreeChannelsMode.Enforce)),
            Quota(db, entitlements)
        );

    private CampaignRunSweepJob SweepJob(FakeMessageBus bus)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CampaignsTestDatabase.NewContext(_tenantId));
        services.AddQuotaLedger<CampaignsDbContext>();
        services.AddScoped<IFreeChannelQuotaUsageReader, EfFreeChannelQuotaUsageReader>();
        services.AddSingleton<IMessageBus>(bus);
        return new CampaignRunSweepJob(
            services.BuildServiceProvider(),
            new SweepOptions(),
            NullLogger<CampaignRunSweepJob>.Instance
        );
    }

    private sealed class SweepOptions : Microsoft.Extensions.Options.IOptionsMonitor<CampaignRunSweepOptions>
    {
        public CampaignRunSweepOptions CurrentValue { get; } = new();

        public CampaignRunSweepOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<CampaignRunSweepOptions, string?> listener) => null;
    }

    private Task<int> ReservedAsync() =>
        CampaignsTestDatabase.ScalarAsync(
            "SELECT ISNULL(SUM(Reserved), 0) FROM QuotaCounters WHERE TenantId = @t",
            ("@t", _tenantId)
        );

    private static FreeChannelQuota Quota(
        CampaignsDbContext db,
        FreeChannelEntitlements? entitlements = null,
        TimeProvider? clock = null
    ) =>
        new(
            new QuotaLedger(db),
            new FakeFreeChannelEntitlementsReader(entitlements),
            UnknownOfficeZone.Instance,
            new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(FreeChannelsMode.Enforce)),
            new FreeChannelUsageThrottle(TimeProvider.System),
            new FakeCorrelationContext(),
            Microsoft.Extensions.Options.Options.Create(new FreeChannelQuotaOptions()),
            clock ?? TimeProvider.System,
            NullLogger<FreeChannelQuota>.Instance
        );

    private CampaignRun Run(int units) =>
        CampaignRun
            .Start(
                _tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                Enumerable
                    .Range(0, units)
                    .Select(i => new RunRecipientDraft($"c-{i}", CampaignChannel.Push, null, null))
                    .ToList()
            )
            .Value;
}
