using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Watch;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Sync;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>COM-011: al tope no se conecta otro buzón por OAuth; reautorizar uno existente no consume.</summary>
public sealed class CompleteOAuthConnectCapacityTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Tenant = Guid.NewGuid();

    private readonly FakeTenantEmailAccountRepository _accounts = new();
    private readonly FakeOAuthConnectionRepository _connections = new();
    private readonly FakeOAuthProviderClient _provider = new(ProviderCode.Gmail);
    private readonly FakeMailboxQuotaLedger _ledger = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task At_the_limit_a_new_mailbox_is_not_connected_and_nothing_is_stored()
    {
        var capacity = TestMailboxCapacity.Create(_ledger, limit: 1, MailboxCapacityMode.Enforce);
        await HoldUnitAsync(capacity, Guid.NewGuid());
        _provider.OnGetAuthorizedEmailAddress = _ => "second@gmail.com";

        var result = await HandleAsync(capacity, "second@gmail.com");

        Assert.True(result.IsFailure);
        Assert.Equal("Mailbox.Limit.Reached", result.Error.Code);
        Assert.Empty(_accounts.Accounts);
        Assert.Empty(_connections.Connections);
        Assert.Equal(1, _ledger.UsedOf(Tenant));
        Assert.Equal(0, _ledger.ReservedOf(Tenant));
    }

    [Fact]
    public async Task A_new_mailbox_under_the_limit_consumes_one_unit_and_publishes_the_usage()
    {
        var capacity = TestMailboxCapacity.Create(_ledger, limit: 2, MailboxCapacityMode.Enforce);
        _provider.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";

        var result = await HandleAsync(capacity, "office@gmail.com");

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _ledger.UsedOf(Tenant));
        Assert.Equal(0, _ledger.ReservedOf(Tenant));
        Assert.Contains(_bus.Published, m => m is TenantUsageSummaryChangedIntegrationEvent);
    }

    [Fact]
    public async Task Reauthorizing_a_mailbox_that_holds_its_unit_succeeds_at_the_limit_without_consuming()
    {
        var capacity = TestMailboxCapacity.Create(_ledger, limit: 1, MailboxCapacityMode.Enforce);
        _provider.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        _provider.ConfiguredScope = "Mail.Read Mail.ReadWrite";
        var account = TenantEmailAccount
            .Create(Tenant, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        _accounts.Accounts.Add(account);
        var connection = OAuthConnection
            .Create(account.Id, ProviderCode.Gmail, _provider.ClientId, "Mail.Read", Now)
            .Value;
        var protector = new FakeEncryptedSecretProtector();
        connection.AttachToken(
            OAuthToken
                .Create(connection.Id, protector.Protect("at"), protector.Protect("rt"), Now.AddHours(1), Now)
                .Value
        );
        _connections.Connections.Add(connection);
        await HoldUnitAsync(capacity, account.Id);

        var result = await HandleAsync(capacity, "office@gmail.com");

        Assert.True(result.IsSuccess);
        Assert.Equal(account.Id, result.Value.AccountId);
        Assert.Equal(1, _ledger.UsedOf(Tenant));
    }

    [Fact]
    public async Task A_failure_after_reserving_returns_the_unit()
    {
        var capacity = TestMailboxCapacity.Create(_ledger, limit: 1, MailboxCapacityMode.Enforce);
        _provider.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        // Buzón IMAP activo de antes del libro (sin unidad): cambiar a Gmail falla después de reservar.
        var account = TenantEmailAccount
            .Create(Tenant, "office@gmail.com", ProviderCode.Imap, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        _accounts.Accounts.Add(account);

        var result = await HandleAsync(capacity, "office@gmail.com");

        Assert.Equal("TenantEmailAccount.CannotChangeProvider", result.Error.Code);
        Assert.Equal(0, _ledger.UsedOf(Tenant));
        Assert.Equal(0, _ledger.ReservedOf(Tenant));
    }

    private async Task HoldUnitAsync(MailboxCapacity capacity, Guid accountId)
    {
        var unit = await capacity.ReserveAsync(Tenant, accountId, CancellationToken.None);
        await capacity.ConfirmAsync(unit.Value, new FakeMessageBus(), CancellationToken.None);
    }

    private Task<Result<CompleteOAuthConnectResult>> HandleAsync(MailboxCapacity capacity, string email)
    {
        var watchClient = new FakeWatchProviderClient(ProviderCode.Gmail);
        var watchSubscriptions = new FakeProviderWatchSubscriptionRepository();
        return CompleteOAuthConnectHandler.Handle(
            new CompleteOAuthConnectCommand(Tenant, ProviderCode.Gmail, Guid.NewGuid(), "auth-code", email),
            new FakeOAuthProviderClientFactory(_provider),
            new OAuthGrantStore(_accounts, _connections, new FakeEncryptedSecretProtector()),
            new AccountProviderSwitcher(
                new FakeSmtpCredentialsRepository(),
                new FakeImapCredentialsRepository(),
                _connections,
                watchSubscriptions,
                new FakeProviderSyncCursorRepository()
            ),
            new AccountConnectionFinisher(
                _accounts,
                watchSubscriptions,
                new FakeWatchProviderClientFactory(watchClient),
                new FakeProviderConnectionAuditLogRepository(),
                _unitOfWork,
                new FakeCorrelationContext()
            ),
            capacity,
            new FakeUserPermissionsProjectionReader(),
            _unitOfWork,
            new HandlerTransactionUnit(_unitOfWork, _bus),
            CancellationToken.None
        );
    }
}
