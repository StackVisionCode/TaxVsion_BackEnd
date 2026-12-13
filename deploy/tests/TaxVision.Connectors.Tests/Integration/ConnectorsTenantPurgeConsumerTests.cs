using System.Net;
using System.Net.Sockets;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Quotas;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Application.Purge;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Audit;
using TaxVision.Connectors.Domain.Permissions;
using TaxVision.Connectors.Domain.RateLimiting;
using TaxVision.Connectors.Domain.Sending;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Sync;
using TaxVision.Connectors.Domain.Watch;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Purge;
using TaxVision.Connectors.Tests.OAuth;
using Wolverine;
using Wolverine.Transports.Tcp;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra solo la oficina pedida (dos oficinas en una base temporal), acusa en cada pasada y revoca
/// cada grant OAuth en el proveedor una vez, después del commit y sin frenar el borrado si falla. Proveedor falso.
/// </summary>
public sealed class ConnectorsTenantPurgeConsumerTests : IAsyncLifetime
{
    private const int RowsPerTenant = ConnectorsTenantPurgeSeed.RowsPerTenant;

    private readonly FakeOAuthProviderClient _oauth = new(ProviderCode.Gmail);
    private readonly FakeEncryptedSecretProtector _protector = new();
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await ConnectorsTenantPurgeSeed.SeedAsync(NewContext, _protector, _target, "target");
        await ConnectorsTenantPurgeSeed.SeedAsync(NewContext, _protector, _other, "other");
    }

    public async Task DisposeAsync()
    {
        foreach (var tenantId in new[] { _target, _other })
        {
            await using var db = NewContext();
            await NewParticipant(db).PurgeAsync(tenantId, default);
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));
        Assert.Equal(["refresh-target"], _oauth.RevokedRefreshTokens);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Connectors", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(RowsPerTenant, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));
        Assert.Single(_oauth.RevokedRefreshTokens);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(RowsPerTenant, await CountAsync(_target));
        Assert.Empty(_oauth.RevokedRefreshTokens);
    }

    [Fact(Timeout = 120_000)]
    public async Task Provider_revocation_failure_does_not_block_the_purge()
    {
        _oauth.ThrowOnRevoke = new HttpRequestException("provider down");
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, Assert.Single(Acks(bus)).DeletedRecords);
    }

    private async Task RunAsync(Guid tenantId, TestMessageContext bus, int attempt = 1)
    {
        await using var db = NewContext();
        await ConnectorsTenantPurgeConsumer.Handle(
            Request(tenantId, attempt),
            NewParticipant(db),
            new HandlerTransactionUnit(db, bus),
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private ConnectorsTenantPurgeParticipant NewParticipant(ConnectorsDbContext db) =>
        new(
            db,
            new FakeOAuthProviderClientFactory(_oauth),
            _protector,
            NullLogger<ConnectorsTenantPurgeParticipant>.Instance
        );

    private static ConnectorsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ConnectorsDbContext>()
                .UseSqlServer(ConnectorsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    internal static TenantPurgeRequestedIntegrationEvent Request(Guid tenantId, int attempt = 1) =>
        new()
        {
            TenantId = tenantId,
            PurgedTenantId = tenantId,
            PurgeRunId = Guid.NewGuid(),
            Attempt = attempt,
            ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
            RequestedAtUtc = DateTime.UtcNow,
        };

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private Task<int> CountAsync(Guid tenantId) => ConnectorsTenantPurgeSeed.CountAsync(NewContext, tenantId);

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

/// <summary>Dos oficinas de prueba con una fila en cada tabla de Connectors.</summary>
internal static class ConnectorsTenantPurgeSeed
{
    // Por oficina: cuenta, conexión, token, IMAP, SMTP, watch, cursor, fallo de fetch, auditoría, recibo de envío,
    // 3 proyecciones, contador y reserva de cuota.
    public const int RowsPerTenant = 16;

    public static async Task SeedAsync(
        Func<ConnectorsDbContext> newContext,
        FakeEncryptedSecretProtector protector,
        Guid tenantId,
        string label
    )
    {
        var now = DateTime.UtcNow;
        var account = TenantEmailAccount
            .Create(tenantId, $"{Guid.NewGuid():N}@example.test", ProviderCode.Gmail, Guid.NewGuid(), now)
            .Value;
        account.MarkConnected(now);
        account.Activate(now);
        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client", "scope", now).Value;
        connection.AttachToken(
            OAuthToken
                .Create(
                    connection.Id,
                    protector.Protect("access"),
                    protector.Protect($"refresh-{label}"),
                    now.AddHours(1),
                    now
                )
                .Value
        );

        await using var db = newContext();
        db.TenantEmailAccounts.Add(account);
        db.OAuthConnections.Add(connection);
        db.ImapCredentials.Add(
            ImapCredentials.Create(account.Id, "imap.example.test", 993, true, "user", protector.Protect("pw")).Value
        );
        db.SmtpCredentials.Add(
            SmtpCredentials.Create(account.Id, "smtp.example.test", 587, true, "user", protector.Protect("pw")).Value
        );
        db.ProviderWatchSubscriptions.Add(
            ProviderWatchSubscription.Create(account.Id, ProviderCode.Gmail, "sub", "topic", now.AddDays(1), now).Value
        );
        db.ProviderSyncCursors.Add(ProviderSyncCursor.Create(account.Id, "cursor", now).Value);
        db.ProviderMessageFetchFailures.Add(ProviderMessageFetchFailure.Create(account.Id, "msg-1", "boom", now).Value);
        db.ProviderConnectionAuditLogs.Add(
            ProviderConnectionAuditLog
                .Create(account.Id, ProviderConnectionAuditAction.Connect, "Connected.", "Success", now)
                .Value
        );
        db.OutboundSendReceipts.Add(OutboundSendReceipt.Reserve(tenantId, account.Id, "key-1", false, now).Value);
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["mail.read"], [])
        );
        db.RolePermissionsProjections.Add(
            RolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["mail.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO QuotaCounters (TenantId, [Key], PeriodKey, Used, Reserved, Sequence, UpdatedAtUtc) VALUES ({tenantId}, 'mailboxes', 'lifetime', 1, 0, 1, {now})"
        );
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO QuotaReservations (TenantId, [Key], OperationId, PeriodKey, Amount, CommittedAmount, Status, CreatedAtUtc) VALUES ({tenantId}, 'mailboxes', {account.Id.ToString()}, 'lifetime', 1, 1, 'Committed', {now})"
        );
    }

    public static async Task<int> CountAsync(Func<ConnectorsDbContext> newContext, Guid tenantId)
    {
        await using var db = newContext();
        var accountIds = db
            .TenantEmailAccounts.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId)
            .Select(a => a.Id);
        var connectionIds = db.OAuthConnections.Where(c => accountIds.Contains(c.AccountId)).Select(c => c.Id);
        return await accountIds.CountAsync()
            + await connectionIds.CountAsync()
            + await db.MailboxHistory.IgnoreQueryFilters().CountAsync(e => e.TenantId == tenantId)
            + await db.Set<OAuthToken>().CountAsync(t => connectionIds.Contains(t.ConnectionId))
            + await db.ImapCredentials.CountAsync(c => accountIds.Contains(c.AccountId))
            + await db.SmtpCredentials.CountAsync(c => accountIds.Contains(c.AccountId))
            + await db.ProviderWatchSubscriptions.CountAsync(w => accountIds.Contains(w.AccountId))
            + await db.ProviderSyncCursors.CountAsync(c => accountIds.Contains(c.AccountId))
            + await db.ProviderMessageFetchFailures.CountAsync(f => accountIds.Contains(f.AccountId))
            + await db.ProviderConnectionAuditLogs.CountAsync(l => accountIds.Contains(l.AccountId))
            + await db.OutboundSendReceipts.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.UserPermissionsProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId)
            + await db.RolePermissionsProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId)
            + await db.Set<QuotaCounter>().CountAsync(c => c.TenantId == tenantId)
            + await db.Set<QuotaReservation>().CountAsync(r => r.TenantId == tenantId);
    }
}

/// <summary>V2-F5-L11 con el host real: el borrado y el acuse se confirman antes de revocar en el proveedor (CON-17).</summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class ConnectorsTenantPurgeHostTests : IAsyncLifetime
{
    private readonly ConnectorsJobHost _host = new("conpurge");
    private readonly FakeOAuthProviderClient _oauth = new(ProviderCode.Gmail);
    private readonly Guid _target = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var ackPort = FreeTcpPort();
        await _host.StartAsync(
            services =>
            {
                services.AddScoped<IOAuthProviderClientFactory>(_ => new FakeOAuthProviderClientFactory(_oauth));
                services.AddScoped<IConnectorsTenantPurgeParticipant, ConnectorsTenantPurgeParticipant>();
            },
            options =>
            {
                options.Discovery.IncludeType(typeof(ConnectorsTenantPurgeConsumer));
                options.PublishMessage<TenantPurgeStepCompletedIntegrationEvent>().ToPort(ackPort).UseDurableOutbox();
            }
        );
        await ConnectorsTenantPurgeSeed.SeedAsync(
            _host.NewContext,
            new FakeEncryptedSecretProtector(),
            _target,
            "target"
        );
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Purge_commits_before_revoking_at_the_provider()
    {
        int? openDuringRevoke = null;
        bool? tokensGoneAtRevoke = null;
        _oauth.OnRevoke = () =>
        {
            openDuringRevoke = _host.Transactions.Open;
            using var db = _host.NewContext();
            tokensGoneAtRevoke = !db.TenantEmailAccounts.IgnoreQueryFilters().Any(a => a.TenantId == _target);
        };

        await _host
            .Services.GetRequiredService<IMessageBus>()
            .InvokeAsync(ConnectorsTenantPurgeConsumerTests.Request(_target));

        Assert.Equal(0, openDuringRevoke);
        Assert.True(tokensGoneAtRevoke);
        Assert.Equal(["refresh-target"], _oauth.RevokedRefreshTokens);
        Assert.Equal(0, await ConnectorsTenantPurgeSeed.CountAsync(_host.NewContext, _target));
        Assert.Equal(1, await _host.WaitForOutgoingAsync(TenantPurgeStepCompletedIntegrationEvent.MessageType));
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
