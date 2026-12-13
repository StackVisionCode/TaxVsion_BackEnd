using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Application.Watch;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Sync;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.Providers;
using TaxVision.Connectors.Tests.Sync;
using TaxVision.Connectors.Tests.Watch;

namespace TaxVision.Connectors.Tests.Accounts;

public class CompleteOAuthConnectHandlerTests
{
    private static readonly DateTime Now = new(2026, 7, 17, 12, 0, 0, DateTimeKind.Utc);

    private sealed record Fixture(
        FakeTenantEmailAccountRepository AccountRepository,
        FakeOAuthConnectionRepository ConnectionRepository,
        FakeOAuthProviderClient ProviderClient,
        FakeEncryptedSecretProtector Protector,
        FakeProviderConnectionAuditLogRepository AuditLogRepository,
        FakeProviderWatchSubscriptionRepository WatchSubscriptionRepository,
        FakeWatchProviderClient WatchClient,
        FakeSmtpCredentialsRepository SmtpCredentials,
        FakeImapCredentialsRepository ImapCredentials,
        FakeProviderSyncCursorRepository SyncCursors,
        FakeUserPermissionsProjectionReader Projections,
        FakeUnitOfWork UnitOfWork,
        FakeMessageBus Bus
    );

    private static Fixture CreateFixture()
    {
        var watchClient = new FakeWatchProviderClient(ProviderCode.Gmail);
        return new(
            new FakeTenantEmailAccountRepository(),
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClient(ProviderCode.Gmail),
            new FakeEncryptedSecretProtector(),
            new FakeProviderConnectionAuditLogRepository(),
            new FakeProviderWatchSubscriptionRepository(),
            watchClient,
            new FakeSmtpCredentialsRepository(),
            new FakeImapCredentialsRepository(),
            new FakeProviderSyncCursorRepository(),
            new FakeUserPermissionsProjectionReader(),
            new FakeUnitOfWork(),
            new FakeMessageBus()
        );
    }

    private static Task<Result<CompleteOAuthConnectResult>> HandleAsync(
        Fixture fixture,
        CompleteOAuthConnectCommand cmd
    ) =>
        CompleteOAuthConnectHandler.Handle(
            cmd,
            new FakeOAuthProviderClientFactory(fixture.ProviderClient),
            new OAuthGrantStore(fixture.AccountRepository, fixture.ConnectionRepository, fixture.Protector),
            new AccountProviderSwitcher(
                fixture.SmtpCredentials,
                fixture.ImapCredentials,
                fixture.ConnectionRepository,
                fixture.WatchSubscriptionRepository,
                fixture.SyncCursors
            ),
            new AccountConnectionFinisher(
                fixture.AccountRepository,
                fixture.WatchSubscriptionRepository,
                new FakeWatchProviderClientFactory(fixture.WatchClient),
                fixture.AuditLogRepository,
                fixture.UnitOfWork,
                new FakeCorrelationContext()
            ),
            TestMailboxCapacity.Create(),
            fixture.Projections,
            fixture.UnitOfWork,
            new HandlerTransactionUnit(fixture.UnitOfWork, fixture.Bus),
            CancellationToken.None
        );

    [Fact]
    public async Task Handle_FirstTimeConnect_CreatesAccountAndConnectionAndPublishesEvent()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "newoffice@gmail.com";

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                tenantId,
                ProviderCode.Gmail,
                userId,
                "auth-code",
                "newoffice@gmail.com",
                CodeVerifier: "pkce-verifier"
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("pkce-verifier", fixture.ProviderClient.ExchangedCodeVerifier);
        Assert.Equal("newoffice@gmail.com", result.Value.EmailAddress);
        Assert.Single(fixture.AccountRepository.Accounts);
        // Regresión del bug de producción del 2026-07-24: la cuenta debe quedar Active al final del
        // handler, en el mismo scope/transacción — antes del fix, la activación se despachaba como un
        // SetupWatchCommand nuevo de Wolverine que corría en OTRA transacción y no veía esta cuenta
        // recién insertada, así que el flujo entero fallaba con 404 aunque los INSERT sí committeaban.
        Assert.Equal(TenantEmailAccountStatus.Active, fixture.AccountRepository.Accounts[0].Status);
        Assert.Single(fixture.ConnectionRepository.Connections);
        Assert.NotNull(fixture.ConnectionRepository.Connections[0].Token);
        // Ya no se despacha SetupWatchCommand vía bus — WatchActivationService corre en proceso.
        Assert.Empty(fixture.Bus.Invoked);
        var published = Assert.Single(fixture.Bus.Published);
        var connectedEvent = Assert.IsType<ConnectorsTenantEmailAccountConnectedIntegrationEvent>(published);
        Assert.Equal("newoffice@gmail.com", connectedEvent.EmailAddress);
        Assert.NotNull(connectedEvent.OwnerUserId);
        Assert.Equal(fixture.AccountRepository.Accounts[0].OwnerUserId, connectedEvent.OwnerUserId);
        Assert.False(connectedEvent.IsOffice);
        Assert.Single(fixture.AuditLogRepository.Entries);
    }

    [Fact]
    public async Task Handle_WatchSetupFails_ReturnsFailureButKeepsPersistedConnection()
    {
        var fixture = CreateFixture();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        fixture.WatchClient.ThrowOnSetup = new WatchProviderException("Gmail watch request returned HTTP 500.");

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                Guid.NewGuid(),
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "office@gmail.com"
            )
        );

        Assert.True(result.IsFailure);
        Assert.Equal("SetupWatchHandler.ProviderFailed", result.Error.Code);
        Assert.Single(fixture.AccountRepository.Accounts);
        Assert.Single(fixture.ConnectionRepository.Connections);
        Assert.Empty(fixture.Bus.Published);
    }

    [Fact]
    public async Task Handle_MissingRefreshToken_FailsCleanWithoutPersisting()
    {
        var fixture = CreateFixture();
        fixture.ProviderClient.OnExchange = (_, _) => new OAuthTokenGrant("access-token", null, 3600);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(Guid.NewGuid(), ProviderCode.Gmail, Guid.NewGuid(), "auth-code")
        );

        Assert.True(result.IsFailure);
        Assert.Equal("CompleteOAuthConnectHandler.MissingRefreshToken", result.Error.Code);
        Assert.Empty(fixture.AccountRepository.Accounts);
        Assert.Empty(fixture.ConnectionRepository.Connections);
    }

    [Fact]
    public async Task Handle_AccountAlreadyHasConnection_FailsCleanAlreadyConnected()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";

        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        fixture.AccountRepository.Accounts.Add(account);
        var existingConnection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client-1", "scope", Now).Value;
        fixture.ConnectionRepository.Connections.Add(existingConnection);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                tenantId,
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "office@gmail.com"
            )
        );

        Assert.True(result.IsFailure);
        Assert.Equal("CompleteOAuthConnectHandler.AlreadyConnected", result.Error.Code);
        Assert.Single(fixture.ConnectionRepository.Connections);
    }

    [Fact]
    public async Task Handle_ActiveConnectionMissingNewScopes_WidensGrantWithoutRearmingWatch()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        fixture.ProviderClient.ConfiguredScope = "Mail.Read Mail.ReadWrite";
        // Si se rearmara el watch, fallaría: la cuenta ya está activa y solo se amplían permisos.
        fixture.WatchClient.ThrowOnSetup = new WatchProviderException("should not be called");

        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        fixture.AccountRepository.Accounts.Add(account);
        var connection = OAuthConnection
            .Create(account.Id, ProviderCode.Gmail, fixture.ProviderClient.ClientId, "Mail.Read", Now)
            .Value;
        var protector = new FakeEncryptedSecretProtector();
        connection.AttachToken(
            OAuthToken
                .Create(connection.Id, protector.Protect("at"), protector.Protect("rt"), Now.AddHours(1), Now)
                .Value
        );
        fixture.ConnectionRepository.Connections.Add(connection);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                tenantId,
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "office@gmail.com"
            )
        );

        Assert.True(result.IsSuccess);
        var updated = Assert.Single(fixture.ConnectionRepository.Connections);
        Assert.Equal(OAuthConnectionStatus.Active, updated.Status);
        Assert.Equal("Mail.Read Mail.ReadWrite", updated.Scope);
        Assert.Empty(updated.MissingScopes(fixture.ProviderClient.ConfiguredScope));
        Assert.Equal(TenantEmailAccountStatus.Active, account.Status);
    }

    [Fact]
    public async Task Handle_ActiveConnectionOfAReplacedApp_MovesToTheNewAppAndRearmsTheWatch()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        var account = TenantEmailAccount.Create(tenantId, "office@gmail.com", ProviderCode.Gmail, userId, Now).Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        account.TakeNewHistory();
        fixture.AccountRepository.Accounts.Add(account);
        var connection = OAuthConnection
            .Create(account.Id, ProviderCode.Gmail, "previous-app", fixture.ProviderClient.ConfiguredScope, Now)
            .Value;
        var protector = new FakeEncryptedSecretProtector();
        connection.AttachToken(
            OAuthToken
                .Create(connection.Id, protector.Protect("at"), protector.Protect("rt"), Now.AddHours(1), Now)
                .Value
        );
        fixture.ConnectionRepository.Connections.Add(connection);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId, "auth-code", "office@gmail.com")
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(fixture.ProviderClient.ClientId, Assert.Single(fixture.ConnectionRepository.Connections).ClientId);
        Assert.Equal(TenantEmailAccountStatus.Active, account.Status);
        var entry = Assert.Single(account.TakeNewHistory());
        Assert.Equal((MailboxHistoryEvent.Reconnected, (Guid?)userId), (entry.Event, entry.ActorUserId));
    }

    [Fact]
    public async Task Handle_SameEmailInAnotherTenant_CreatesSeparateAccountForThisTenant()
    {
        // Modelo (TenantId, Email) igual que Auth: la MISMA persona (mismo buzón) puede conectarlo en
        // cada oficina/tenant suyo. El bloqueo global anterior (EmailBelongsToAnotherTenant) se quitó.
        var fixture = CreateFixture();
        var thisTenant = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "shared@gmail.com";

        var otherTenantAccount = TenantEmailAccount
            .Create(Guid.NewGuid(), "shared@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        fixture.AccountRepository.Accounts.Add(otherTenantAccount);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                thisTenant,
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "shared@gmail.com"
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(2, fixture.AccountRepository.Accounts.Count); // el de otro tenant + el nuevo de este
        Assert.Contains(fixture.AccountRepository.Accounts, a => a.TenantId == thisTenant);
    }

    [Fact]
    public async Task Handle_MailboxDoesNotMatchUserEmail_FailsWithIdentityMismatch()
    {
        // Política estricta: el buzón autorizado (del proveedor) debe ser el email de login del usuario.
        var fixture = CreateFixture();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "someoneelse@gmail.com";

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                Guid.NewGuid(),
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "me@myoffice.com"
            )
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Connectors.EmailIdentity.Mismatch", result.Error.Code);
        Assert.Empty(fixture.AccountRepository.Accounts);
    }

    [Fact]
    public async Task Handle_MissingInitiatorEmail_FailsWithMissingInitiator()
    {
        // Si por lo que sea no vino el email del usuario en el state, no se conecta nada.
        var fixture = CreateFixture();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(Guid.NewGuid(), ProviderCode.Gmail, Guid.NewGuid(), "auth-code")
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Connectors.EmailIdentity.MissingInitiator", result.Error.Code);
    }

    [Fact]
    public async Task Handle_ProviderThrowsOnExchange_ReturnsProviderFailedWithoutPersisting()
    {
        var fixture = CreateFixture();
        fixture.ProviderClient.ThrowOnExchange = new OAuthProviderException("token endpoint returned 400");

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(Guid.NewGuid(), ProviderCode.Gmail, Guid.NewGuid(), "bad-code")
        );

        Assert.True(result.IsFailure);
        Assert.Equal("CompleteOAuthConnectHandler.ProviderFailed", result.Error.Code);
        Assert.Empty(fixture.AccountRepository.Accounts);
    }

    [Fact]
    public async Task Handle_ReconnectingExistingDisconnectedAccount_ReusesAccountWithoutCreatingDuplicate()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";

        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        account.Disconnect(Now);
        fixture.AccountRepository.Accounts.Add(account);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                tenantId,
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "office@gmail.com"
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(account.Id, result.Value.AccountId);
        Assert.Single(fixture.AccountRepository.Accounts);
        Assert.Single(fixture.ConnectionRepository.Connections);
    }

    [Fact]
    public async Task Handle_ReinvitedOffboardedUser_ReconnectingTheirMailbox_TakesOverTheDisconnectedRow()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var formerUserId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "jane@gmail.com";

        // Buzón personal del retirado: desconectado y purgado (sin OAuthConnection) por el retiro.
        var account = TenantEmailAccount
            .Create(tenantId, "jane@gmail.com", ProviderCode.Gmail, formerUserId, Now, ownerUserId: formerUserId)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        account.Disconnect(Now);
        fixture.AccountRepository.Accounts.Add(account);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, newUserId, "auth-code", "jane@gmail.com")
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(account.Id, result.Value.AccountId);
        Assert.Single(fixture.AccountRepository.Accounts);
        Assert.Equal(newUserId, account.OwnerUserId);
        Assert.Equal(formerUserId, account.CreatedByUserId);
        Assert.Equal(TenantEmailAccountStatus.Active, account.Status);
        var visible = await fixture.AccountRepository.ListVisibleAsync(tenantId, newUserId, includeOffice: false);
        Assert.Contains(visible, a => a.Id == account.Id);
    }

    [Fact]
    public async Task Handle_ReconnectingAccountWithRevokedConnection_ReusesTheSameConnectionAndTokenRows()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        fixture.ProviderClient.OnExchange = (_, _) =>
            new OAuthTokenGrant("new-access-token", "new-refresh-token", 3600);

        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        account.Disconnect(Now);
        fixture.AccountRepository.Accounts.Add(account);

        var connection = OAuthConnection
            .Create(account.Id, ProviderCode.Gmail, "old-client-id", "old-scope", Now)
            .Value;
        var token = OAuthToken
            .Create(
                connection.Id,
                fixture.Protector.Protect("old-access"),
                fixture.Protector.Protect("old-refresh"),
                Now.AddHours(1),
                Now
            )
            .Value;
        connection.AttachToken(token);
        connection.Revoke(Now);
        fixture.ConnectionRepository.Connections.Add(connection);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                tenantId,
                ProviderCode.Gmail,
                Guid.NewGuid(),
                "auth-code",
                "office@gmail.com"
            )
        );

        Assert.True(result.IsSuccess);
        var persistedConnection = Assert.Single(fixture.ConnectionRepository.Connections);
        Assert.Equal(connection.Id, persistedConnection.Id);
        Assert.Equal(OAuthConnectionStatus.Active, persistedConnection.Status);
        Assert.Equal("fake-client-id", persistedConnection.ClientId);
        Assert.NotNull(persistedConnection.Token);
        Assert.Equal(token.Id, persistedConnection.Token!.Id);
        Assert.Equal("new-refresh-token", fixture.Protector.Unprotect(persistedConnection.Token.RefreshTokenCipher));
    }

    [Fact]
    public async Task Callback_ConnectionExpired_Reconnects()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@gmail.com";
        var account = TenantEmailAccount
            .Create(tenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        account.MarkError(
            new TenantEmailAccountErrorCause(TenantEmailAccountErrorSource.OAuthRefresh, "x", "y", "c"),
            Now
        );
        fixture.AccountRepository.Accounts.Add(account);
        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client", "fake-scope", Now).Value;
        connection.AttachToken(
            OAuthToken
                .Create(
                    connection.Id,
                    fixture.Protector.Protect("old-access"),
                    fixture.Protector.Protect("old-refresh"),
                    Now.AddHours(-1),
                    Now
                )
                .Value
        );
        connection.MarkExpired();
        fixture.ConnectionRepository.Connections.Add(connection);

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, Guid.NewGuid(), "code", "office@gmail.com")
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(OAuthConnectionStatus.Active, connection.Status);
        Assert.Equal(TenantEmailAccountStatus.Active, account.Status);
    }

    /// <summary>
    /// Reconectar por OAuth sobre un account que estaba en IMAP debe sincronizar el ProviderCode del
    /// aggregate con el nuevo proveedor y purgar las credenciales IMAP/SMTP viejas. Regresión del bug
    /// visto en producción el 2026-10-19: el UI quedaba mostrando "Imap" aunque la connection activa
    /// era Gmail OAuth, porque el handler nunca llamaba <c>account.ChangeProvider</c>.
    /// </summary>
    // CON-13: el cursor del proveedor anterior reventaba el history.list de Gmail.
    [Fact]
    public async Task Handle_ReconnectWithDifferentProvider_ResetsTheSyncCursor()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        const string email = "office@example.com";
        var account = TenantEmailAccount.Create(tenantId, email, ProviderCode.Imap, userId, Now).Value;
        account.Disconnect(Now);
        await fixture.AccountRepository.AddAsync(account);
        await fixture.SyncCursors.AddAsync(ProviderSyncCursor.Create(account.Id, "1:42", Now).Value);
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => email;

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId, "auth-code", email)
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(fixture.SyncCursors.Cursors);
    }

    [Fact]
    public async Task Handle_ReconnectWithTheSameProvider_KeepsCredentialsAndCursor()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        const string email = "office@gmail.com";
        var account = TenantEmailAccount.Create(tenantId, email, ProviderCode.Gmail, userId, Now).Value;
        account.Disconnect(Now);
        await fixture.AccountRepository.AddAsync(account);
        var cipher = EncryptedSecret.Create(new byte[] { 1 }, new byte[12], new byte[16], 1).Value;
        await fixture.ImapCredentials.AddAsync(
            ImapCredentials.Create(account.Id, "imap.example.com", 993, true, email, cipher).Value
        );
        await fixture.SmtpCredentials.AddAsync(
            SmtpCredentials.Create(account.Id, "smtp.example.com", 587, true, email, cipher).Value
        );
        await fixture.SyncCursors.AddAsync(ProviderSyncCursor.Create(account.Id, "history-1", Now).Value);
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => email;

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId, "auth-code", email)
        );

        Assert.True(result.IsSuccess);
        Assert.Single(fixture.ImapCredentials.Credentials);
        Assert.Single(fixture.SmtpCredentials.Credentials);
        Assert.Single(fixture.SyncCursors.Cursors);
    }

    [Fact]
    public async Task Handle_ProviderChangeOnAnActiveAccount_FailsWithoutSavingOrPurging()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        const string email = "office@example.com";
        var account = TenantEmailAccount.Create(tenantId, email, ProviderCode.Imap, userId, Now).Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        await fixture.AccountRepository.AddAsync(account);
        var cipher = EncryptedSecret.Create(new byte[] { 1 }, new byte[12], new byte[16], 1).Value;
        await fixture.ImapCredentials.AddAsync(
            ImapCredentials.Create(account.Id, "imap.example.com", 993, true, email, cipher).Value
        );
        await fixture.SyncCursors.AddAsync(ProviderSyncCursor.Create(account.Id, "1:42", Now).Value);
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => email;

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId, "auth-code", email)
        );

        Assert.Equal("TenantEmailAccount.CannotChangeProvider", result.Error.Code);
        Assert.Equal(0, fixture.UnitOfWork.SaveChangesCallCount);
        Assert.Equal(ProviderCode.Imap, account.ProviderCode);
        Assert.Single(fixture.ImapCredentials.Credentials);
        Assert.Single(fixture.SyncCursors.Cursors);
        Assert.Empty(fixture.Bus.Published);
    }

    [Fact]
    public async Task Handle_ReconnectWithDifferentProvider_SwitchesProviderCodeAndPurgesStaleCreds()
    {
        var fixture = CreateFixture();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        const string email = "office@example.com";

        // Account previo creado como IMAP, luego desconectado por el usuario.
        var existingAccount = TenantEmailAccount
            .Create(tenantId, email, ProviderCode.Imap, userId, Now.AddDays(-10))
            .Value;
        existingAccount.MarkConnected(Now.AddDays(-10));
        existingAccount.Activate(Now.AddDays(-10));
        existingAccount.Disconnect(Now.AddHours(-1));
        await fixture.AccountRepository.AddAsync(existingAccount);

        // Credenciales IMAP+SMTP viejas (deben purgarse al switch a OAuth).
        var passwordCipher = EncryptedSecret.Create(new byte[] { 1 }, new byte[12], new byte[16], 1).Value;
        var imap = ImapCredentials
            .Create(existingAccount.Id, "imap.example.com", 993, true, email, passwordCipher)
            .Value;
        var smtp = SmtpCredentials
            .Create(existingAccount.Id, "smtp.example.com", 587, true, email, passwordCipher)
            .Value;
        await fixture.ImapCredentials.AddAsync(imap);
        await fixture.SmtpCredentials.AddAsync(smtp);

        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => email;

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(tenantId, ProviderCode.Gmail, userId, "auth-code", email)
        );

        Assert.True(result.IsSuccess);
        var account = Assert.Single(fixture.AccountRepository.Accounts);
        Assert.Equal(ProviderCode.Gmail, account.ProviderCode);
        Assert.Empty(fixture.ImapCredentials.Credentials);
        Assert.Empty(fixture.SmtpCredentials.Credentials);

        // El evento integration lleva el ProviderCode NUEVO para que Postmaster reconcile su proyección.
        var publishedConnected = fixture
            .Bus.Published.OfType<ConnectorsTenantEmailAccountConnectedIntegrationEvent>()
            .Single();
        Assert.Equal(ProviderCode.Gmail.ToString(), publishedConnected.ProviderCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_InitiatorNoLongerActive_FailsClosedWithoutExchangingOrPersisting(bool asOffice)
    {
        // Retirado/suspendido (o sin proyección) entre el inicio y el callback: ni personal ni de oficina.
        var fixture = CreateFixture();
        var userId = Guid.NewGuid();
        fixture.Projections.WithoutActiveProjection.Add(userId);
        var exchanged = false;
        fixture.ProviderClient.OnExchange = (_, _) =>
        {
            exchanged = true;
            return new OAuthTokenGrant("access-token", "refresh-token", 3600);
        };
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "leaver@gmail.com";

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                Guid.NewGuid(),
                ProviderCode.Gmail,
                userId,
                "auth-code",
                "leaver@gmail.com",
                AsOffice: asOffice
            )
        );

        Assert.True(result.IsFailure);
        Assert.Equal(ConnectInitiatorGuard.InactiveCode, result.Error.Code);
        Assert.False(exchanged);
        Assert.Empty(fixture.AccountRepository.Accounts);
        Assert.Empty(fixture.ConnectionRepository.Connections);
        Assert.Empty(fixture.Bus.Published);
        Assert.Empty(fixture.AuditLogRepository.Entries);
        Assert.Equal(0, fixture.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Handle_PlatformAdminInitiator_SkipsTheProjectionCheck()
    {
        // PlatformAdmin no tiene proyección en el tenant (la autorización normal también se la salta).
        var fixture = CreateFixture();
        var userId = Guid.NewGuid();
        fixture.Projections.WithoutActiveProjection.Add(userId);
        fixture.ProviderClient.OnGetAuthorizedEmailAddress = _ => "office@firm.com";

        var result = await HandleAsync(
            fixture,
            new CompleteOAuthConnectCommand(
                Guid.NewGuid(),
                ProviderCode.Gmail,
                userId,
                "auth-code",
                AsOffice: true,
                InitiatorIsPlatformAdmin: true
            )
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(0, fixture.Projections.Calls);
        Assert.Single(fixture.AccountRepository.Accounts);
    }
}
