using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Accounts.Consumers;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Watch;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// Al retirar (offboard) a un empleado: sus buzones PERSONALES se desconectan y se purgan sus
/// secretos; los de OFICINA (y los de otros empleados) no se tocan.
/// </summary>
public sealed class PurgeOffboardedMailboxesHandlerTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Harness
    {
        public FakeTenantEmailAccountRepository Accounts { get; } = new();
        public FakeOAuthConnectionRepository OAuth { get; } = new();
        public FakeImapCredentialsRepository Imap { get; } = new();
        public FakeSmtpCredentialsRepository Smtp { get; } = new();
        public FakeProviderWatchSubscriptionRepository Watches { get; } = new();
        public FakeOAuthProviderClient ProviderClient { get; } = new(ProviderCode.Gmail);
        public FakeEncryptedSecretProtector Protector { get; } = new();
        public FakeProviderConnectionAuditLogRepository Audit { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeMessageBus Bus { get; } = new();
        public TrackingOutboxUnit Unit { get; }

        public Harness() => Unit = new TrackingOutboxUnit(UnitOfWork, Bus);

        public Task Run(Guid tenantId, Guid leaverUserId) =>
            PurgeOffboardedMailboxesHandler.Handle(
                new PurgeOffboardedMailboxesCommand(tenantId, leaverUserId, "corr-offboard"),
                Accounts,
                OAuth,
                Imap,
                Smtp,
                Watches,
                new FakeOAuthProviderClientFactory(ProviderClient),
                Protector,
                Audit,
                TestMailboxCapacity.Create(),
                Unit,
                new FakeCorrelationContext(),
                NullLogger<TenantEmailAccount>.Instance,
                CancellationToken.None
            );

        public TenantEmailAccount SeedConnectedMailbox(Guid tenantId, Guid? ownerUserId, string email)
        {
            var account = TenantEmailAccount
                .Create(tenantId, email, ProviderCode.Gmail, Guid.NewGuid(), Now, ownerUserId: ownerUserId)
                .Value;
            account.MarkConnected(Now);
            account.Activate(Now);
            Accounts.Accounts.Add(account);

            var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client-1", "scope", Now).Value;
            var token = OAuthToken
                .Create(
                    connection.Id,
                    Protector.Protect("access"),
                    Protector.Protect("refresh-token"),
                    Now.AddHours(1),
                    Now
                )
                .Value;
            connection.AttachToken(token);
            OAuth.Connections.Add(connection);

            Imap.Credentials.Add(
                ImapCredentials
                    .Create(account.Id, "imap.gmail.com", 993, true, email, Protector.Protect("imap-pass"))
                    .Value
            );
            Smtp.Credentials.Add(
                SmtpCredentials
                    .Create(account.Id, "smtp.gmail.com", 587, true, email, Protector.Protect("smtp-pass"))
                    .Value
            );
            return account;
        }
    }

    [Fact]
    public async Task Personal_mailbox_is_disconnected_and_its_secrets_purged()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        var account = harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");

        await harness.Run(tenantId, leaver);

        Assert.Equal(TenantEmailAccountStatus.Disconnected, account.Status);
        Assert.Empty(harness.OAuth.Connections); // token + connection purgados
        Assert.Empty(harness.Imap.Credentials);
        Assert.Empty(harness.Smtp.Credentials);
        Assert.Contains("refresh-token", harness.ProviderClient.RevokedRefreshTokens);
        Assert.Single(harness.Bus.Published.OfType<ConnectorsTenantEmailAccountDisconnectedIntegrationEvent>());
        Assert.Single(harness.Audit.Entries);
    }

    // El paso del retiro se acusa cuando la purga quedó guardada, no cuando el consumer la reenvió.
    [Fact]
    public async Task The_offboarding_step_is_acknowledged_with_the_purge_committed()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");
        var openAtAck = new List<bool>();
        harness.Bus.OnPublish = message =>
        {
            if (message is UserOffboardingStepCompletedIntegrationEvent)
                openAtAck.Add(harness.Unit.IsOpen);
        };

        await harness.Run(tenantId, leaver);

        var ack = Assert.Single(harness.Bus.Published.OfType<UserOffboardingStepCompletedIntegrationEvent>());
        Assert.Equal(
            ("Connectors", nameof(ConnectorsUserOffboardedConsumer), tenantId, leaver, "corr-offboard"),
            (ack.Service, ack.Step, ack.TenantId, ack.UserId, ack.CorrelationId)
        );
        Assert.Equal([true], openAtAck);
        Assert.True(harness.Unit.Committed);
    }

    [Fact]
    public async Task The_purge_and_the_disconnected_events_commit_together()
    {
        // Lo publicado va por el outbox de la unidad: sale con el guardado o no sale.
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver@outlook.com");
        var openAtPublish = new List<bool>();
        harness.Bus.OnPublish = _ => openAtPublish.Add(harness.Unit.IsOpen);

        await harness.Run(tenantId, leaver);

        Assert.Equal([true, true, true], openAtPublish);
        Assert.True(harness.Unit.Committed);
        Assert.Equal(1, harness.UnitOfWork.SaveChangesCallCount);
        Assert.All(
            harness.Bus.Published.OfType<ConnectorsTenantEmailAccountDisconnectedIntegrationEvent>(),
            evt =>
            {
                Assert.Equal(leaver, evt.OwnerUserId);
                Assert.False(evt.IsOffice);
            }
        );
    }

    // El proveedor se llama con la purga ya confirmada, nunca con la transacción abierta.
    [Fact]
    public async Task Provider_revocation_runs_after_the_unit_commits()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");
        bool? openAtRevoke = null;
        var savesAtRevoke = -1;
        harness.ProviderClient.OnRevoke = () =>
        {
            openAtRevoke = harness.Unit.IsOpen;
            savesAtRevoke = harness.UnitOfWork.SaveChangesCallCount;
        };

        await harness.Run(tenantId, leaver);

        Assert.False(openAtRevoke);
        Assert.Equal(1, savesAtRevoke);
        Assert.Contains("refresh-token", harness.ProviderClient.RevokedRefreshTokens);
    }

    [Fact]
    public async Task Office_and_other_users_mailboxes_are_left_untouched()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var otherUser = Guid.NewGuid();
        var harness = new Harness();
        var office = harness.SeedConnectedMailbox(tenantId, ownerUserId: null, "office@taxpro.com");
        var others = harness.SeedConnectedMailbox(tenantId, otherUser, "colleague@gmail.com");

        await harness.Run(tenantId, leaver);

        Assert.Equal(TenantEmailAccountStatus.Active, office.Status);
        Assert.Equal(TenantEmailAccountStatus.Active, others.Status);
        Assert.Equal(2, harness.OAuth.Connections.Count);
        Assert.Empty(harness.Bus.Published.OfType<ConnectorsTenantEmailAccountDisconnectedIntegrationEvent>());
    }

    // Sin buzones personales no hay nada que purgar, pero el paso igual se cumple: sin acuse quedaría incompleto.
    [Fact]
    public async Task No_personal_mailboxes_purges_nothing_but_still_acknowledges_the_step()
    {
        var tenantId = Guid.NewGuid();
        var harness = new Harness();

        await harness.Run(tenantId, Guid.NewGuid());

        Assert.Empty(harness.Bus.Published.OfType<ConnectorsTenantEmailAccountDisconnectedIntegrationEvent>());
        Assert.Empty(harness.Audit.Entries);
        Assert.Single(harness.Bus.Published.OfType<UserOffboardingStepCompletedIntegrationEvent>());
        Assert.True(harness.Unit.Committed);
    }

    [Fact]
    public async Task Offboarding_impact_counts_the_employees_personal_mailboxes()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");
        harness.SeedConnectedMailbox(tenantId, leaver, "leaver2@gmail.com");
        harness.SeedConnectedMailbox(tenantId, ownerUserId: null, "office@taxpro.com"); // oficina no cuenta
        harness.SeedConnectedMailbox(tenantId, Guid.NewGuid(), "colleague@gmail.com"); // de otro no cuenta

        var result = await OffboardingImpactHandler.Handle(
            new OffboardingImpactQuery(tenantId, leaver),
            harness.Accounts,
            CancellationToken.None
        );

        Assert.Equal(2, result.PersonalMailboxes);
    }

    [Fact]
    public async Task A_failing_provider_revocation_does_not_stop_the_purge()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        harness.ProviderClient.ThrowOnRevoke = new TaskCanceledException("provider timeout");
        var account = harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");

        await harness.Run(tenantId, leaver);

        Assert.Equal(TenantEmailAccountStatus.Disconnected, account.Status);
        Assert.Empty(harness.OAuth.Connections);
        Assert.Empty(harness.Imap.Credentials);
        Assert.Equal(1, harness.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_inbound_push_of_a_purged_mailbox_stops_renewing()
    {
        var tenantId = Guid.NewGuid();
        var leaver = Guid.NewGuid();
        var harness = new Harness();
        var account = harness.SeedConnectedMailbox(tenantId, leaver, "leaver@gmail.com");
        var watch = ProviderWatchSubscription
            .Create(account.Id, ProviderCode.Gmail, "history-1", "topic", DateTime.UtcNow.AddDays(3), DateTime.UtcNow)
            .Value;
        harness.Watches.Subscriptions.Add(watch);

        await harness.Run(tenantId, leaver);

        Assert.Equal(ProviderWatchStatus.Removed, watch.Status);
        Assert.Empty(await harness.Watches.ListExpiringBeforeAsync(DateTime.UtcNow.AddDays(30)));
    }
}
