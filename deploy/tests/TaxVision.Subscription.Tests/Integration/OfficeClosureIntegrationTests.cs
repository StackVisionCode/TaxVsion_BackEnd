using System.Net;
using System.Net.Sockets;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Subscription.Infrastructure.Scheduling;
using Wolverine;
using Wolverine.Transports.Tcp;
using Xunit;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// CP-03 y PW-05 contra SQL real, solo con filas propias. El aviso de cierre y la fecha anotada se confirman juntos y
/// una segunda pasada no repite el aviso. La propuesta del operador se guarda, se lee y se decide una sola vez.
/// </summary>
public sealed class OfficeClosureIntegrationTests : IAsyncLifetime
{
    private readonly SubscriptionIntegrationDb _db = new();
    private readonly string _schema = SubscriptionWolverineHost.NewSchema("cp03");
    private IHost _host = null!;

    public async Task InitializeAsync() => _host = await StartHostAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        await using (var db = _db.NewContext())
            await db
                .OperatorPlanChangeProposals.IgnoreQueryFilters()
                .Where(p => p.TenantId == _db.TenantId)
                .ExecuteDeleteAsync();
        await _db.CleanupAsync();
        await SubscriptionWolverineHost.DropSchemaAsync(_schema);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_closure_notice_and_its_mark_commit_together_and_go_out_once()
    {
        await SeedCancelledAsync(daysAgo: 85);
        var job = new OfficeClosureJob(ScopeFactory, lockFactory: null!, NullLogger<OfficeClosureJob>.Instance);
        var policy = new OfficeClosurePolicy(UnpaidGraceDays: 30, ExportWindowDays: 90);

        var first = await job.AdvanceAsync([_db.TenantId], policy, DateTime.UtcNow, default);
        var second = await job.AdvanceAsync([_db.TenantId], policy, DateTime.UtcNow, default);

        Assert.Equal((1, 1), (first.Committed, second.Committed));
        Assert.Equal(1, await OutgoingAsync(OfficeClosureNoticeDueIntegrationEvent.MessageType));
        await using var db = _db.NewContext();
        var subscription = await db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(s => s.TenantId == _db.TenantId);
        Assert.Equal(7, subscription.ClosureNoticeDaysSent);
        Assert.NotNull(subscription.ClosureDueAtUtc);
        Assert.Null(subscription.ClosureRequestedAtUtc);
    }

    // D-78: el plazo de la prueba vencida sale de la fila de la base (solo lectura).
    [Fact(Timeout = 60_000)]
    public async Task The_job_reads_the_expired_trial_window_from_the_settings_row()
    {
        await using var db = _db.NewContext();
        var row = await db.PlatformCommercialSettings.AsNoTracking().SingleAsync();

        var policy = await OfficeClosureJob.PolicyAsync(new PlatformCommercialSettingsRepository(db), default);

        Assert.Equal(row.TrialExpiredClosureDays, policy.TrialExportWindowDays);
        Assert.InRange(row.TrialExpiredClosureDays, 7, 366);
    }

    [Fact(Timeout = 120_000)]
    public async Task An_operator_proposal_is_stored_read_and_decided_once()
    {
        var nowUtc = DateTime.UtcNow;
        await using (var db = _db.NewContext())
        {
            var repository = new OperatorPlanChangeProposalRepository(db);
            var proposal = OperatorPlanChangeProposal
                .Propose(
                    _db.TenantId,
                    "pro",
                    "Pro",
                    "Monthly",
                    "Upgrade",
                    6900,
                    "USD",
                    true,
                    null,
                    "Customer asked by phone, ticket 123",
                    Guid.NewGuid(),
                    nowUtc
                )
                .Value;
            await repository.AddAsync(proposal);
            await db.SaveChangesAsync();
        }

        Guid id;
        await using (var db = _db.NewContext())
        {
            var pending = Assert.Single(
                await new OperatorPlanChangeProposalRepository(db).ListPendingAsync(_db.TenantId)
            );
            id = pending.Id;
            Assert.Equal(nowUtc.AddDays(7), pending.ExpiresAtUtc, TimeSpan.FromSeconds(1));
            Assert.True(pending.Approve(Guid.NewGuid(), DateTime.UtcNow).IsSuccess);
            await db.SaveChangesAsync();
        }

        await using (var db = _db.NewContext())
        {
            var repository = new OperatorPlanChangeProposalRepository(db);
            Assert.Empty(await repository.ListPendingAsync(_db.TenantId));
            var decided = await repository.GetAsync(_db.TenantId, id);
            Assert.Equal(OperatorPlanChangeProposalStatus.Approved, decided!.Status);
            Assert.True(decided.Reject(Guid.NewGuid(), DateTime.UtcNow).IsFailure);
        }
    }

    // Cancelada hace 85 días: le toca el aviso de 7 días, no el cierre.
    private async Task SeedCancelledAsync(int daysAgo)
    {
        await _db.SeedActiveSubscriptionAsync();
        await using var db = _db.NewContext();
        var subscription = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(s => s.TenantId == _db.TenantId);
        subscription.CancelImmediately("Office asked to cancel", Guid.Empty, DateTime.UtcNow.AddDays(-daysAgo));
        await db.SaveChangesAsync();
    }

    private IServiceScopeFactory ScopeFactory => _host.Services.GetRequiredService<IServiceScopeFactory>();

    private Task<IHost> StartHostAsync()
    {
        var closedPort = FreeTcpPort();
        return SubscriptionWolverineHost.StartAsync(
            _schema,
            options =>
            {
                options.Durability.KeepAfterMessageHandling = TimeSpan.FromMinutes(5);
                options.PublishMessage<OfficeClosureNoticeDueIntegrationEvent>().ToPort(closedPort).UseDurableOutbox();
                options.PublishMessage<OfficeClosureDueIntegrationEvent>().ToPort(closedPort).UseDurableOutbox();
            }
        );
    }

    private Task<int> OutgoingAsync(string messageType) =>
        SubscriptionWolverineHost.CountRowsAsync(
            _schema,
            "wolverine_outgoing_envelopes",
            $"message_type LIKE '%{messageType}%'"
        );

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
