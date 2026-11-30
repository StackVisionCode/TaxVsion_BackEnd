using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Sync;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>COM-011: el alta IMAP cuenta igual que OAuth; al tope no se guarda nada.</summary>
public sealed class ConnectManualAccountCapacityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task At_the_limit_the_manual_mailbox_is_refused_and_the_unit_is_not_committed()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        var held = await capacity.ReserveAsync(Tenant, Guid.NewGuid(), CancellationToken.None);
        await capacity.ConfirmAsync(held.Value, new FakeMessageBus(), CancellationToken.None);
        var unitOfWork = new FakeUnitOfWork();
        var unit = new TrackingOutboxUnit(unitOfWork, new FakeMessageBus());

        var result = await HandleAsync(capacity, unitOfWork, unit);

        Assert.Equal("Mailbox.Limit.Reached", result.Error.Code);
        Assert.False(unit.Committed);
        Assert.Equal(1, ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task Under_the_limit_the_manual_mailbox_consumes_one_unit()
    {
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        var unitOfWork = new FakeUnitOfWork();
        var unit = new TrackingOutboxUnit(unitOfWork, new FakeMessageBus());

        var result = await HandleAsync(capacity, unitOfWork, unit);

        Assert.True(result.IsSuccess);
        Assert.True(unit.Committed);
        Assert.Equal(1, ledger.UsedOf(Tenant));
    }

    private static Task<BuildingBlocks.Results.Result<ConnectManualAccountResult>> HandleAsync(
        MailboxCapacity capacity,
        FakeUnitOfWork unitOfWork,
        TrackingOutboxUnit unit
    )
    {
        var accounts = new FakeTenantEmailAccountRepository();
        var imap = new FakeImapCredentialsRepository();
        var smtp = new FakeSmtpCredentialsRepository();
        var watch = new FakeProviderWatchSubscriptionRepository();
        return ConnectManualAccountHandler.Handle(
            new ConnectManualAccountCommand(
                Tenant,
                Guid.NewGuid(),
                "office@example.com",
                "office@example.com",
                "Front Office",
                "imap.example.com",
                993,
                true,
                "imap-user",
                "imap-pass",
                "smtp.example.com",
                587,
                true,
                "smtp-user",
                "smtp-pass"
            ),
            new ManualAccountProvisioner(
                accounts,
                imap,
                smtp,
                new FakeEncryptedSecretProtector(),
                new AccountProviderSwitcher(
                    smtp,
                    imap,
                    new FakeOAuthConnectionRepository(),
                    watch,
                    new FakeProviderSyncCursorRepository()
                ),
                unitOfWork
            ),
            new FakeManualAccountConnectivityValidator(),
            new AccountConnectionFinisher(
                accounts,
                watch,
                new FakeWatchProviderClientFactory(client: null),
                new FakeProviderConnectionAuditLogRepository(),
                unitOfWork,
                new FakeCorrelationContext()
            ),
            capacity,
            new FakeUserPermissionsProjectionReader(),
            unitOfWork,
            unit,
            CancellationToken.None
        );
    }
}
