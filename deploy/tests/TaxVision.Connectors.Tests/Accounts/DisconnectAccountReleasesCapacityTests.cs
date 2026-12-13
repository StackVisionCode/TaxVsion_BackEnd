using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>COM-011: desconectar un buzón libera su unidad; después cabe otro.</summary>
public sealed class DisconnectAccountReleasesCapacityTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Disconnecting_frees_the_unit_so_another_mailbox_fits()
    {
        var tenantId = Guid.NewGuid();
        var ledger = new FakeMailboxQuotaLedger();
        var capacity = TestMailboxCapacity.Create(ledger, limit: 1, MailboxCapacityMode.Enforce);
        var accounts = new FakeTenantEmailAccountRepository();
        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        accounts.Accounts.Add(account);
        var unit = await capacity.ReserveAsync(tenantId, account.Id, CancellationToken.None);
        await capacity.ConfirmAsync(unit.Value, new FakeMessageBus(), CancellationToken.None);

        var result = await DisconnectAccountHandler.Handle(
            new DisconnectAccountCommand(tenantId, account.Id),
            accounts,
            new FakeOAuthConnectionRepository(),
            new FakeImapCredentialsRepository(),
            new FakeSmtpCredentialsRepository(),
            new FakeProviderWatchSubscriptionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            new FakeEncryptedSecretProtector(),
            new FakeProviderConnectionAuditLogRepository(),
            capacity,
            new HandlerTransactionUnit(new FakeUnitOfWork(), new FakeMessageBus()),
            new FakeCorrelationContext(),
            NullLogger<DisconnectAccountCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(0, ledger.UsedOf(tenantId));
        var next = await capacity.ReserveAsync(tenantId, Guid.NewGuid(), CancellationToken.None);
        Assert.True(next.IsSuccess);
    }
}
