using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// CMP-016/019 en SQL Server: el tope por destinatario cuenta con la fecha del run, la concurrencia ve solo los runs
/// abiertos con Push o In-App, el candado de aperturas queda atado a la transacción y el control guarda su historial.
/// </summary>
public sealed class FreeChannelUsageIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 29, 17, 0, 0, DateTimeKind.Utc);
    private static readonly FrequencyWindow Window = new(Now.Date, Now.Date.AddDays(-6));
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CampaignsTestDatabase.DeleteTenantAsync(_tenantId);
        await CampaignsTestDatabase.DeleteTenantAsync(_otherTenant);
    }

    [Fact]
    public async Task Recent_sends_count_accepted_and_pending_units_by_the_run_date()
    {
        await SeedAsync(
            Closed(_tenantId, "c-1", Now.AddHours(-1), CampaignChannel.Push),
            Closed(_tenantId, "c-1", Now.AddDays(-3), CampaignChannel.Push),
            Closed(_tenantId, "c-1", Now.AddDays(-9), CampaignChannel.Push),
            Open(_tenantId, "c-2", Now.AddHours(-2), CampaignChannel.Push),
            Skipped(_tenantId, "c-3", Now.AddHours(-1), CampaignChannel.Push),
            Closed(_tenantId, "c-1", Now.AddHours(-1), CampaignChannel.InApp),
            Closed(_otherTenant, "c-1", Now.AddHours(-1), CampaignChannel.Push)
        );

        await using var db = CampaignsTestDatabase.NewContext(_tenantId);
        var counts = await new CampaignRunRepository(db).CountRecentSendsAsync(
            _tenantId,
            CampaignChannel.Push,
            ["c-1", "c-2", "c-3", "c-4"],
            Window
        );

        Assert.Equal(new RecipientSendCount(1, 2), counts["c-1"]);
        Assert.Equal(new RecipientSendCount(1, 1), counts["c-2"]);
        Assert.False(counts.ContainsKey("c-3"));
        Assert.False(counts.ContainsKey("c-4"));
    }

    [Fact]
    public async Task Open_free_channel_runs_ignore_closed_email_and_fully_skipped_runs()
    {
        await SeedAsync(
            Open(_tenantId, "c-1", Now, CampaignChannel.Push),
            Open(_tenantId, "c-2", Now, CampaignChannel.InApp),
            Open(_tenantId, "ana@x.com", Now, CampaignChannel.Email),
            Closed(_tenantId, "c-3", Now, CampaignChannel.Push),
            Open(_otherTenant, "c-4", Now, CampaignChannel.Push)
        );

        await using var db = CampaignsTestDatabase.NewContext(_tenantId);

        Assert.Equal(2, await new CampaignRunRepository(db).CountOpenFreeChannelRunsAsync(_tenantId));
    }

    [Fact]
    public async Task The_opening_lock_is_held_by_the_transaction_until_it_ends()
    {
        await using var db = CampaignsTestDatabase.NewContext(_tenantId);
        var resource = $"campaigns-free-channel-open:{_tenantId:N}";

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await new CampaignRunRepository(db).LockFreeChannelOpeningsAsync(_tenantId);
            Assert.Equal("Exclusive", await LockModeAsync(db, resource));
            await transaction.RollbackAsync();
        }

        // Suelto al terminar: otra transacción lo toma sin esperar el tiempo límite.
        await using var other = CampaignsTestDatabase.NewContext(_tenantId);
        await using (var next = await other.Database.BeginTransactionAsync())
        {
            var started = DateTime.UtcNow;
            await new CampaignRunRepository(other).LockFreeChannelOpeningsAsync(_tenantId);
            Assert.Equal("Exclusive", await LockModeAsync(other, resource));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
            await next.RollbackAsync();
        }
    }

    [Fact]
    public async Task The_platform_policy_is_seeded_on_first_change_and_keeps_its_history()
    {
        var admin = Guid.NewGuid();
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var repository = new FreeChannelPolicyRepository(db);
            Assert.Null(await repository.GetLimitsAsync(CancellationToken.None));
            var policy = FreeChannelPolicy.CreateDefault(Now);
            policy.StartEnforcing("Go live", admin, Now);
            policy.ChangeDeviceFreshness(DeviceFreshness.FromDays(45).Value, "Longer season", admin, Now);
            policy.DisablePush("Pause push", admin, Now);
            await repository.AddAsync(policy, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using (var db = CampaignsTestDatabase.NewContext(_otherTenant))
        {
            var repository = new FreeChannelPolicyRepository(db);
            var limits = await repository.GetLimitsAsync(CancellationToken.None);
            var history = await repository.ListChangesAsync(10, CancellationToken.None);

            Assert.Equal((FreeChannelsMode.Enforce, 45), (limits!.Mode, limits.DeviceFreshness.Days));
            // El apagado se guarda aunque la columna tenga valor por defecto encendido.
            Assert.Equal((false, true), (limits.PushEnabled, limits.InAppEnabled));
            Assert.Equal(["DeviceFreshness", "Mode", "PushChannel"], history.Select(h => h.Setting).Order());
        }
    }

    [Fact]
    public async Task A_control_keeps_its_state_and_history_across_contexts()
    {
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var control = CampaignChannelControl.Open(_tenantId, CampaignChannel.Push, Now).Value;
            control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now);
            await new CampaignChannelControlRepository(db).AddAsync(control, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var repository = new CampaignChannelControlRepository(db);
            var control = await repository.GetAsync(_tenantId, CampaignChannel.Push, CancellationToken.None);
            control!.Recover(
                ChannelControlReason.Create("false_alarm", "checked").Value,
                ChannelControlActor.PlatformAdmin(Guid.NewGuid()),
                Now.AddHours(1)
            );
            await db.SaveChangesAsync();
        }

        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var control = await new CampaignChannelControlRepository(db).GetWithHistoryAsync(
                _tenantId,
                CampaignChannel.Push,
                CancellationToken.None
            );

            Assert.Equal(CampaignChannelState.Available, control!.State);
            Assert.Equal(
                [CampaignChannelState.TemporarilyThrottled, CampaignChannelState.Available],
                control.History.OrderBy(h => h.AtUtc).Select(h => h.ToState)
            );
            Assert.Null(
                await new CampaignChannelControlRepository(db).GetAsync(
                    _otherTenant,
                    CampaignChannel.Push,
                    CancellationToken.None
                )
            );
        }
    }

    private static async Task<string> LockModeAsync(DbContext db, string resource) =>
        await db
            .Database.SqlQuery<string>($"SELECT APPLOCK_MODE('public', {resource}, 'Transaction') AS Value")
            .SingleAsync();

    private async Task SeedAsync(params CampaignRun[] runs)
    {
        await using var db = CampaignsTestDatabase.NewContext(_tenantId);
        foreach (var run in runs)
        {
            db.CampaignRuns.Add(run);
            db.Entry(run).Property(r => r.CreatedAtUtc).CurrentValue = _dates[run.Id];
        }
        await db.SaveChangesAsync();
    }

    private readonly Dictionary<Guid, DateTime> _dates = [];

    private CampaignRun Open(Guid tenantId, string contactRef, DateTime at, CampaignChannel channel)
    {
        var run = CampaignRun
            .Start(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(contactRef, channel, contactRef, null)]
            )
            .Value;
        _dates[run.Id] = at;
        return run;
    }

    private CampaignRun Closed(Guid tenantId, string contactRef, DateTime at, CampaignChannel channel)
    {
        var run = Open(tenantId, contactRef, at, channel);
        run.MarkFundsReserved();
        var unit = run.Recipients.Single();
        run.MarkDispatched(unit.Id);
        run.ApplyResult(unit.DispatchId, DispatchOutcome.Accepted, null, null);
        return run;
    }

    private CampaignRun Skipped(Guid tenantId, string contactRef, DateTime at, CampaignChannel channel)
    {
        var run = CampaignRun
            .Start(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(contactRef, channel, null, null, SkipReason: "frequency_cap")]
            )
            .Value;
        _dates[run.Id] = at;
        return run;
    }
}
