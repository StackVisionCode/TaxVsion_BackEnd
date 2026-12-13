using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.OAuth;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

public class AccountManagementHandlersTests
{
    private static readonly DateTime Now = new(2026, 7, 17, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task InitiateOAuthConnect_ReturnsAuthorizationUrlContainingAFreshState()
    {
        var providerClient = new FakeOAuthProviderClient(ProviderCode.Gmail);
        var stateStore = new InMemoryOAuthConnectStateStore();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var result = await InitiateOAuthConnectHandler.Handle(
            new InitiateOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId),
            new FakeOAuthProviderClientFactory(providerClient),
            stateStore,
            Microsoft.Extensions.Options.Options.Create(
                new TaxVision.Connectors.Application.Common.ConnectorsPortalOptions()
            ),
            new TestPlatform("localhost"),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.StartsWith("https://provider.example.com/authorize?", result.Value.AuthorizationUrl);

        var state = result.Value.AuthorizationUrl.Split("state=")[1].Split('&')[0];
        var consumed = await stateStore.ConsumeAsync(state);
        Assert.NotNull(consumed);
        Assert.Equal(tenantId, consumed!.TenantId);
        Assert.Equal(userId, consumed.InitiatedByUserId);
    }

    [Fact]
    public async Task InitiateAdminConsent_ReturnsUrlContainingAFreshState()
    {
        var stateStore = new InMemoryOAuthConnectStateStore();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var result = await InitiateAdminConsentHandler.Handle(
            new InitiateAdminConsentCommand(tenantId, userId),
            new FakeMicrosoftAdminConsentClient(),
            stateStore,
            CancellationToken.None
        );

        Assert.Contains("https://provider.example.com/adminconsent?state=", result.Url);

        var state = result.Url.Split("state=")[1];
        var consumed = await stateStore.ConsumeAsync(state);
        Assert.NotNull(consumed);
        Assert.Equal(tenantId, consumed!.TenantId);
        Assert.Equal(ProviderCode.Graph, consumed.ProviderCode);
    }

    [Fact]
    public async Task ListTenantEmailAccounts_ReturnsOnlyAccountsForThatTenant()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var ownAccount = TenantEmailAccount
            .Create(tenantId, "mine@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        var otherAccount = TenantEmailAccount
            .Create(Guid.NewGuid(), "other@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        repository.Accounts.Add(ownAccount);
        repository.Accounts.Add(otherAccount);

        var accounts = await ListTenantEmailAccountsHandler.Handle(
            new ListTenantEmailAccountsQuery(tenantId, Guid.NewGuid()),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            new FakeMailboxLimitReader(null),
            CancellationToken.None
        );

        // Ambas son de oficina (sin dueño) → la del tenant llamante se ve, la de otro tenant no.
        var dto = Assert.Single(accounts);
        Assert.Equal("mine@gmail.com", dto.EmailAddress);
    }

    [Fact]
    public async Task ListTenantEmailAccounts_ReportsScopesTheActiveConnectionHasNotGranted()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var account = TenantEmailAccount
            .Create(tenantId, "office@outlook.com", ProviderCode.Graph, Guid.NewGuid(), Now)
            .Value;
        repository.Accounts.Add(account);
        var connections = new FakeOAuthConnectionRepository();
        var connection = OAuthConnection
            .Create(account.Id, ProviderCode.Graph, "fake-client-id", "Mail.Read Mail.Send", Now)
            .Value;
        var protector = new FakeEncryptedSecretProtector();
        connection.AttachToken(
            OAuthToken
                .Create(connection.Id, protector.Protect("at"), protector.Protect("rt"), Now.AddHours(1), Now)
                .Value
        );
        connections.Connections.Add(connection);
        var client = new FakeOAuthProviderClient(ProviderCode.Graph)
        {
            ConfiguredScope = "Mail.Read Mail.ReadWrite Mail.Send",
        };

        var accounts = await ListTenantEmailAccountsHandler.Handle(
            new ListTenantEmailAccountsQuery(tenantId, Guid.NewGuid()),
            repository,
            connections,
            new FakeOAuthProviderClientFactory(client),
            new FakeMailboxLimitReader(null),
            CancellationToken.None
        );

        Assert.Equal(["Mail.ReadWrite"], Assert.Single(accounts).MissingScopes);
    }

    [Fact]
    public async Task GetTenantEmailAccount_ForAnotherTenant_ReturnsNotFound()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var account = TenantEmailAccount
            .Create(Guid.NewGuid(), "someone@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        repository.Accounts.Add(account);

        var result = await GetTenantEmailAccountHandler.Handle(
            new GetTenantEmailAccountQuery(Guid.NewGuid(), account.Id, Guid.NewGuid()),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("TenantEmailAccount.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task GetTenantEmailAccount_PersonalOfAnotherUser_ReturnsNotFound()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var personal = TenantEmailAccount
            .Create(tenantId, "colleague@gmail.com", ProviderCode.Gmail, owner, Now, ownerUserId: owner)
            .Value;
        repository.Accounts.Add(personal);

        var result = await GetTenantEmailAccountHandler.Handle(
            new GetTenantEmailAccountQuery(tenantId, personal.Id, Guid.NewGuid()), // otro usuario
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("TenantEmailAccount.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task ListVisible_HidesOtherEmployeesPersonalMailboxes()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var me = Guid.NewGuid();
        repository.Accounts.Add(
            TenantEmailAccount.Create(tenantId, "office@taxpro.com", ProviderCode.Gmail, Guid.NewGuid(), Now).Value
        );
        repository.Accounts.Add(
            TenantEmailAccount.Create(tenantId, "me@taxpro.com", ProviderCode.Gmail, me, Now, ownerUserId: me).Value
        );
        repository.Accounts.Add(
            TenantEmailAccount
                .Create(
                    tenantId,
                    "colleague@taxpro.com",
                    ProviderCode.Gmail,
                    Guid.NewGuid(),
                    Now,
                    ownerUserId: Guid.NewGuid()
                )
                .Value
        );

        var accounts = await ListTenantEmailAccountsHandler.Handle(
            new ListTenantEmailAccountsQuery(tenantId, me),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            new FakeMailboxLimitReader(null),
            CancellationToken.None
        );

        // Oficina + el mío; NO el personal del colega.
        Assert.Equal(2, accounts.Count);
        Assert.Contains(accounts, a => a.IsOffice);
        Assert.Contains(accounts, a => a.EmailAddress == "me@taxpro.com");
        Assert.DoesNotContain(accounts, a => a.EmailAddress == "colleague@taxpro.com");
    }

    [Fact]
    public async Task ListVisible_WithoutOfficeAccess_HidesOfficeMailbox()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var me = Guid.NewGuid();
        repository.Accounts.Add(
            TenantEmailAccount.Create(tenantId, "office@taxpro.com", ProviderCode.Gmail, Guid.NewGuid(), Now).Value
        );
        repository.Accounts.Add(
            TenantEmailAccount.Create(tenantId, "me@taxpro.com", ProviderCode.Gmail, me, Now, ownerUserId: me).Value
        );

        var accounts = await ListTenantEmailAccountsHandler.Handle(
            new ListTenantEmailAccountsQuery(tenantId, me, CanSeeOffice: false),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            new FakeMailboxLimitReader(null),
            CancellationToken.None
        );

        // Sin office.read: solo el propio; la oficina desaparece.
        var dto = Assert.Single(accounts);
        Assert.Equal("me@taxpro.com", dto.EmailAddress);
        Assert.DoesNotContain(accounts, a => a.IsOffice);
    }

    [Fact]
    public async Task GetTenantEmailAccount_OfficeWithoutOfficeAccess_ReturnsNotFound()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var office = TenantEmailAccount
            .Create(tenantId, "office@taxpro.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        repository.Accounts.Add(office);

        var denied = await GetTenantEmailAccountHandler.Handle(
            new GetTenantEmailAccountQuery(tenantId, office.Id, Guid.NewGuid(), CanSeeOffice: false),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            CancellationToken.None
        );
        Assert.True(denied.IsFailure);
        Assert.Equal("TenantEmailAccount.NotFound", denied.Error.Code);

        // Con office.read sí lo ve.
        var allowed = await GetTenantEmailAccountHandler.Handle(
            new GetTenantEmailAccountQuery(tenantId, office.Id, Guid.NewGuid(), CanSeeOffice: true),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            CancellationToken.None
        );
        Assert.True(allowed.IsSuccess);
        Assert.True(allowed.Value.IsOffice);
    }

    // COR-10: Correspondence llena su proyección de dueños con esto.
    [Fact]
    public async Task ListMailboxAddresses_CarriesOwnerAndState()
    {
        var repository = new FakeTenantEmailAccountRepository();
        var tenantId = Guid.NewGuid();
        var me = Guid.NewGuid();
        var office = TenantEmailAccount.Create(tenantId, "office@taxpro.com", ProviderCode.Gmail, me, Now).Value;
        office.MarkConnected(Now);
        office.Activate(Now);
        var personal = TenantEmailAccount
            .Create(tenantId, "me@taxpro.com", ProviderCode.Gmail, me, Now, ownerUserId: me)
            .Value;
        personal.MarkConnected(Now);
        personal.Activate(Now);
        personal.Disconnect(Now);
        repository.Accounts.AddRange([office, personal]);

        var mailboxes = await ListMailboxAddressesHandler.Handle(
            new ListMailboxAddressesQuery(tenantId),
            repository,
            CancellationToken.None
        );

        var officeRow = mailboxes.Single(x => x.AccountId == office.Id);
        Assert.Null(officeRow.OwnerUserId);
        Assert.True(officeRow.IsActive);
        Assert.True(officeRow.IsOffice);
        var personalRow = mailboxes.Single(x => x.AccountId == personal.Id);
        Assert.Equal(me, personalRow.OwnerUserId);
        Assert.False(personalRow.IsActive);
        Assert.False(personalRow.IsOffice);
    }

    [Fact]
    public async Task DisconnectAccount_RevokesConnectionAndPublishesEvent()
    {
        var accountRepository = new FakeTenantEmailAccountRepository();
        var connectionRepository = new FakeOAuthConnectionRepository();
        var providerClient = new FakeOAuthProviderClient(ProviderCode.Gmail);
        var protector = new FakeEncryptedSecretProtector();
        var auditLogRepository = new FakeProviderConnectionAuditLogRepository();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new FakeMessageBus();

        var tenantId = Guid.NewGuid();
        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        accountRepository.Accounts.Add(account);

        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client-1", "scope", Now).Value;
        var token = OAuthToken
            .Create(
                connection.Id,
                protector.Protect("access"),
                protector.Protect("refresh-token"),
                Now.AddHours(1),
                Now
            )
            .Value;
        connection.AttachToken(token);
        connectionRepository.Connections.Add(connection);

        var result = await DisconnectAccountHandler.Handle(
            new DisconnectAccountCommand(tenantId, account.Id),
            accountRepository,
            connectionRepository,
            new FakeImapCredentialsRepository(),
            new FakeSmtpCredentialsRepository(),
            new FakeProviderWatchSubscriptionRepository(),
            new FakeOAuthProviderClientFactory(providerClient),
            protector,
            auditLogRepository,
            TestMailboxCapacity.Create(),
            new HandlerTransactionUnit(unitOfWork, bus),
            new FakeCorrelationContext(),
            NullLogger<DisconnectAccountCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantEmailAccountStatus.Disconnected, account.Status);
        Assert.Equal(OAuthConnectionStatus.Revoked, connection.Status);
        Assert.Contains("refresh-token", providerClient.RevokedRefreshTokens);
        Assert.Single(auditLogRepository.Entries);
        var published = Assert.IsType<ConnectorsTenantEmailAccountDisconnectedIntegrationEvent>(
            Assert.Single(bus.Published)
        );
        Assert.Null(published.OwnerUserId);
        Assert.True(published.IsOffice);
    }

    // F2-07 (CN-06): desconectar borra el token y las contraseñas IMAP/SMTP guardadas; el grant se revoca antes.
    [Fact]
    public async Task DisconnectAccount_ForgetsTheTokenAndTheStoredPasswords()
    {
        var accountRepository = new FakeTenantEmailAccountRepository();
        var connectionRepository = new FakeOAuthConnectionRepository();
        var imapRepository = new FakeImapCredentialsRepository();
        var smtpRepository = new FakeSmtpCredentialsRepository();
        var providerClient = new FakeOAuthProviderClient(ProviderCode.Gmail);
        var protector = new FakeEncryptedSecretProtector();
        var tenantId = Guid.NewGuid();
        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        accountRepository.Accounts.Add(account);
        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client-1", "scope", Now).Value;
        connection.AttachToken(
            OAuthToken
                .Create(
                    connection.Id,
                    protector.Protect("access"),
                    protector.Protect("refresh-token"),
                    Now.AddHours(1),
                    Now
                )
                .Value
        );
        connectionRepository.Connections.Add(connection);
        var secret = EncryptedSecret.Create("app-password", protector).Value;
        imapRepository.Credentials.Add(
            ImapCredentials.Create(account.Id, "imap.gmail.com", 993, true, "office@gmail.com", secret).Value
        );
        smtpRepository.Credentials.Add(
            SmtpCredentials.Create(account.Id, "smtp.gmail.com", 587, true, "office@gmail.com", secret).Value
        );

        var result = await DisconnectAccountHandler.Handle(
            new DisconnectAccountCommand(tenantId, account.Id),
            accountRepository,
            connectionRepository,
            imapRepository,
            smtpRepository,
            new FakeProviderWatchSubscriptionRepository(),
            new FakeOAuthProviderClientFactory(providerClient),
            protector,
            new FakeProviderConnectionAuditLogRepository(),
            TestMailboxCapacity.Create(),
            new HandlerTransactionUnit(new FakeUnitOfWork(), new FakeMessageBus()),
            new FakeCorrelationContext(),
            NullLogger<DisconnectAccountCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(connectionRepository.Connections);
        Assert.Empty(imapRepository.Credentials);
        Assert.Empty(smtpRepository.Credentials);
        Assert.Contains("refresh-token", providerClient.RevokedRefreshTokens);
    }

    [Fact]
    public async Task DisconnectAccount_StopsTheInboundPush_AndSurvivesAFailingRevocation()
    {
        var accountRepository = new FakeTenantEmailAccountRepository();
        var connectionRepository = new FakeOAuthConnectionRepository();
        var watchRepository = new FakeProviderWatchSubscriptionRepository();
        var providerClient = new FakeOAuthProviderClient(ProviderCode.Gmail)
        {
            ThrowOnRevoke = new HttpRequestException("provider down"),
        };
        var protector = new FakeEncryptedSecretProtector();
        var tenantId = Guid.NewGuid();
        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        accountRepository.Accounts.Add(account);
        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client-1", "scope", Now).Value;
        connection.AttachToken(
            OAuthToken
                .Create(connection.Id, protector.Protect("access"), protector.Protect("refresh"), Now.AddHours(1), Now)
                .Value
        );
        connectionRepository.Connections.Add(connection);
        var watch = TaxVision
            .Connectors.Domain.Watch.ProviderWatchSubscription.Create(
                account.Id,
                ProviderCode.Gmail,
                "history-1",
                "topic",
                DateTime.UtcNow.AddDays(3),
                DateTime.UtcNow
            )
            .Value;
        watchRepository.Subscriptions.Add(watch);

        var result = await DisconnectAccountHandler.Handle(
            new DisconnectAccountCommand(tenantId, account.Id),
            accountRepository,
            connectionRepository,
            new FakeImapCredentialsRepository(),
            new FakeSmtpCredentialsRepository(),
            watchRepository,
            new FakeOAuthProviderClientFactory(providerClient),
            protector,
            new FakeProviderConnectionAuditLogRepository(),
            TestMailboxCapacity.Create(),
            new HandlerTransactionUnit(new FakeUnitOfWork(), new FakeMessageBus()),
            new FakeCorrelationContext(),
            NullLogger<DisconnectAccountCommand>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantEmailAccountStatus.Disconnected, account.Status);
        Assert.Equal(TaxVision.Connectors.Domain.Watch.ProviderWatchStatus.Removed, watch.Status);
    }
}
