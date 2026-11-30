using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Sesión única (takeover con vale). Blinda el invariante central: si el usuario ya tiene una sesión
/// activa, el login NO mintea — devuelve un vale; y el canje del vale revoca las anteriores, emite la
/// nueva y avisa en tiempo real a cada dispositivo revocado.
/// </summary>
public sealed class SessionTakeoverTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static User BuildUser() =>
        User.Register(TenantId, "Test", "User", "user@example.com", "hash", UserActorType.TenantAdmin).Value;

    private static Tenant BuildTenant() =>
        Tenant.Register(TenantId, "office", "Office", TenantKind.Customer, "America/Santo_Domingo").Value;

    private static UserSession BuildSession(Guid userId, SessionSurface surface = SessionSurface.Workspace) =>
        UserSession.Start(TenantId, userId, "Device", "ua", "127.0.0.1", surface);

    private static Task<SessionOutcome> SignIn(
        User user,
        FakeSessions sessions,
        FakeIssuer issuer,
        SessionSurface surface,
        ISessionLifetimeGate? lifetime = null
    ) =>
        SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            BuildTenant(),
            ["pwd"],
            deviceName: null,
            mustEnrollMfa: false,
            surface,
            new FakeRoles(),
            issuer,
            sessions,
            new FakeTakeoverStore(),
            lifetime ?? new FakeSessionLifetimeGate(),
            CancellationToken.None
        );

    // Una sesión vencida (inactividad o vida máxima) sigue sin revocar hasta el barrido, pero ya no está en uso.
    [Theory]
    [InlineData("idle_timeout")]
    [InlineData("absolute_lifetime")]
    public async Task An_expired_web_session_lets_the_new_sign_in_through_without_takeover(string endReason)
    {
        var user = BuildUser();
        var expired = BuildSession(user.Id);
        var issuer = new FakeIssuer();

        var outcome = await SignIn(
            user,
            new FakeSessions { Active = [expired] },
            issuer,
            SessionSurface.Workspace,
            new PerSessionGate(new Dictionary<Guid, string> { [expired.Id] = endReason })
        );

        Assert.False(outcome.TakeoverRequired);
        Assert.Equal(1, issuer.StartCount);
    }

    [Fact]
    public async Task An_expired_app_session_lets_the_new_app_sign_in_through()
    {
        var user = BuildUser();
        var expired = BuildSession(user.Id, SessionSurface.Mobile);

        var outcome = await SignIn(
            user,
            new FakeSessions { Active = [expired] },
            new FakeIssuer(),
            SessionSurface.Mobile,
            new PerSessionGate(new Dictionary<Guid, string> { [expired.Id] = "absolute_lifetime" })
        );

        Assert.False(outcome.TakeoverRequired);
    }

    [Fact]
    public async Task A_live_session_next_to_expired_ones_still_asks_for_takeover()
    {
        var user = BuildUser();
        var expired = BuildSession(user.Id);
        var live = BuildSession(user.Id);
        var issuer = new FakeIssuer();

        var outcome = await SignIn(
            user,
            new FakeSessions { Active = [expired, live] },
            issuer,
            SessionSurface.Workspace,
            new PerSessionGate(new Dictionary<Guid, string> { [expired.Id] = "idle_timeout" })
        );

        Assert.True(outcome.TakeoverRequired);
        Assert.Equal(0, issuer.StartCount);
    }

    // Decisión del dueño: una sesión web y una móvil pueden convivir; la sesión única se cuenta por canal.
    [Fact]
    public async Task An_open_web_session_does_not_block_signing_in_on_the_app()
    {
        var user = BuildUser();
        var issuer = new FakeIssuer();

        var outcome = await SignIn(
            user,
            new FakeSessions { Active = [BuildSession(user.Id)] },
            issuer,
            SessionSurface.Mobile
        );

        Assert.False(outcome.TakeoverRequired);
        Assert.Equal(SessionSurface.Mobile, issuer.LastSurface);
    }

    [Fact]
    public async Task An_open_app_session_does_not_block_signing_in_on_the_web()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id, SessionSurface.Mobile)] };

        var outcome = await SignIn(user, sessions, new FakeIssuer(), SessionSurface.Workspace);

        Assert.False(outcome.TakeoverRequired);
    }

    [Fact]
    public async Task A_second_app_session_asks_for_takeover()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id, SessionSurface.Mobile)] };

        var outcome = await SignIn(user, sessions, new FakeIssuer(), SessionSurface.Mobile);

        Assert.True(outcome.TakeoverRequired);
    }

    [Fact]
    public async Task Taking_over_on_the_app_keeps_the_web_session_open()
    {
        var user = BuildUser();
        var web = BuildSession(user.Id);
        var mobile = BuildSession(user.Id, SessionSurface.Mobile);
        var sessions = new FakeSessions { Active = [web, mobile] };
        var denylist = new RecordingDenylist();
        var publisher = new RecordingRevocationPublisher();
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null, Surface: SessionSurface.Mobile),
        };

        var result = await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid(), Surface: SessionSurface.Mobile),
            store,
            new StubUsers(user),
            new StubTenants(BuildTenant()),
            new FakeRoles(),
            new FakeIssuer(),
            sessions,
            new FakeMfa(),
            new FakeSecureTokens(),
            denylist,
            publisher,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal([mobile.Id], sessions.Revoked);
        Assert.False(sessions.RevokeAllCalled);
        Assert.Single(denylist.Denied);
        Assert.Single(publisher.Published);
    }

    [Fact]
    public async Task Takeover_publishes_session_ended_for_the_superseded_session()
    {
        var user = BuildUser();
        var web = BuildSession(user.Id);
        var mobile = BuildSession(user.Id, SessionSurface.Mobile);
        var bus = new FakeMessageBus();
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null, Surface: SessionSurface.Mobile),
        };

        await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid(), Surface: SessionSurface.Mobile),
            store,
            new StubUsers(user),
            new StubTenants(BuildTenant()),
            new FakeRoles(),
            new FakeIssuer(),
            new FakeSessions { Active = [web, mobile] },
            new FakeMfa(),
            new FakeSecureTokens(),
            new RecordingDenylist(),
            new RecordingRevocationPublisher(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            bus,
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        var ended = Assert.Single(
            bus.Published.OfType<BuildingBlocks.Messaging.AuthIntegrationEvents.SessionEndedIntegrationEvent>()
        );
        Assert.Equal(mobile.Id, ended.SessionId);
        Assert.Equal("single_session_superseded", ended.Reason);
        Assert.Equal("Mobile", ended.Channel);
        Assert.Equal(TenantId, ended.TenantId);
        Assert.Equal(user.Id, ended.UserId);
    }

    [Fact]
    public async Task Existing_session_returns_takeover_ticket_and_does_not_mint()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var store = new FakeTakeoverStore();
        var issuer = new FakeIssuer();

        var outcome = await SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            BuildTenant(),
            ["pwd"],
            deviceName: null,
            mustEnrollMfa: false,
            SessionSurface.Workspace,
            new FakeRoles(),
            issuer,
            sessions,
            store,
            new FakeSessionLifetimeGate(),
            CancellationToken.None
        );

        Assert.True(outcome.TakeoverRequired);
        Assert.NotNull(outcome.TakeoverTicket);
        Assert.Equal(1, store.IssueCount);
        Assert.Equal(0, issuer.StartCount); // NO se mintea con sesión previa
    }

    [Fact]
    public async Task Account_login_with_an_open_workspace_session_asks_for_takeover_for_the_account()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var store = new FakeTakeoverStore();

        var outcome = await SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            BuildTenant(),
            ["pwd", "handoff"],
            deviceName: null,
            mustEnrollMfa: false,
            SessionSurface.Account,
            new FakeRoles(),
            new FakeIssuer(),
            sessions,
            store,
            new FakeSessionLifetimeGate(),
            CancellationToken.None
        );

        Assert.True(outcome.TakeoverRequired);
        Assert.Equal(SessionSurface.Account, store.LastIssued?.Surface);
    }

    [Fact]
    public async Task No_existing_session_issues_tokens()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [] };
        var store = new FakeTakeoverStore();
        var issuer = new FakeIssuer();

        var outcome = await SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            BuildTenant(),
            ["pwd"],
            deviceName: null,
            mustEnrollMfa: false,
            SessionSurface.Workspace,
            new FakeRoles(),
            issuer,
            sessions,
            store,
            new FakeSessionLifetimeGate(),
            CancellationToken.None
        );

        Assert.False(outcome.TakeoverRequired);
        Assert.NotNull(outcome.Tokens);
        Assert.Equal(0, store.IssueCount);
        Assert.Equal(1, issuer.StartCount);
    }

    [Fact]
    public async Task A_takeover_is_only_confirmed_on_the_surface_that_asked_for_it()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null, Surface: SessionSurface.Account),
        };

        var result = await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid()),
            store,
            new StubUsers(user),
            new StubTenants(BuildTenant()),
            new FakeRoles(),
            new FakeIssuer(),
            sessions,
            new FakeMfa(),
            new FakeSecureTokens(),
            new RecordingDenylist(),
            new RecordingRevocationPublisher(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        Assert.Equal("Auth.TakeoverInvalid", result.Error.Code);
        Assert.False(sessions.RevokeAllCalled);
        Assert.Empty(sessions.Revoked);
    }

    [Fact]
    public async Task Takeover_invalid_ticket_returns_TakeoverInvalid()
    {
        var store = new FakeTakeoverStore { ToConsume = null };

        var result = await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid()),
            store,
            new ExplodingUsers(),
            new ExplodingTenants(),
            new FakeRoles(),
            new FakeIssuer(),
            new FakeSessions(),
            new FakeMfa(),
            new FakeSecureTokens(),
            new RecordingDenylist(),
            new RecordingRevocationPublisher(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.TakeoverInvalid", result.Error.Code);
    }

    [Fact]
    public async Task Takeover_valid_ticket_revokes_previous_issues_and_publishes()
    {
        var user = BuildUser();
        var previous = new List<UserSession> { BuildSession(user.Id), BuildSession(user.Id) };
        var sessions = new FakeSessions { Active = previous };
        var denylist = new RecordingDenylist();
        var publisher = new RecordingRevocationPublisher();
        var issuer = new FakeIssuer();
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null, MustEnrollMfa: false),
        };

        var result = await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid()),
            store,
            new StubUsers(user),
            new StubTenants(BuildTenant()),
            new FakeRoles(),
            issuer,
            sessions,
            new FakeMfa(),
            new FakeSecureTokens(),
            denylist,
            publisher,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Tokens);
        Assert.Equal(previous.Select(session => session.Id).Order(), sessions.Revoked.Order());
        Assert.Equal(1, issuer.StartCount);
        Assert.Equal(2, denylist.Denied.Count); // ambas sesiones previas
        Assert.Equal(2, publisher.Published.Count); // aviso en tiempo real a ambas
    }

    [Fact]
    public async Task Takeover_does_not_open_an_office_that_did_not_pay()
    {
        var user = User.Register(
            TenantId,
            "Test",
            "User",
            "user@example.com",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        var tenant = BuildTenant();
        tenant.SetBillingAccess(true, "Suspended");
        var issuer = new FakeIssuer();

        var result = await TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid()),
            new FakeTakeoverStore
            {
                ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null, MustEnrollMfa: false),
            },
            new StubUsers(user),
            new StubTenants(tenant),
            new FakeRoles(),
            issuer,
            new FakeSessions(),
            new FakeMfa(),
            new FakeSecureTokens(),
            new RecordingDenylist(),
            new RecordingRevocationPublisher(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.SubscriptionInactive", result.Error.Code);
        Assert.Equal(0, issuer.StartCount);
    }

    [Fact]
    public async Task Takeover_does_not_open_a_session_on_an_account_secured_after_the_password()
    {
        // El vale nació antes de que la oficina asegurara la cuenta: ya no abre sesión ni corta la otra.
        var user = BuildUser().Secure();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var store = new FakeTakeoverStore { ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd"], null) };

        var result = await Confirm(store, user, sessions, new FakeMfa());

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.TakeoverInvalid", result.Error.Code);
        Assert.Empty(sessions.Revoked);
    }

    // ---- "no volver a pedirme el código" cuando hubo interstitial ----

    [Fact]
    public async Task The_remembered_device_survives_the_takeover()
    {
        // Se marca la casilla ANTES del interstitial, cuando todavía no hay sesión donde colgar el
        // dispositivo. Antes el pedido se perdía en silencio: el usuario confirmaba, entraba, y el
        // login siguiente le volvía a pedir el código sin explicación.
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var mfa = new FakeMfa();
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd", "otp"], null, RememberDevice: true),
        };

        var result = await Confirm(store, user, sessions, mfa);

        Assert.True(result.IsSuccess);
        Assert.Equal("token", result.Value.Tokens!.DeviceToken);
        var device = Assert.Single(mfa.Added);
        Assert.Equal(user.Id, device.UserId);
    }

    [Fact]
    public async Task Without_the_request_the_takeover_marks_no_device()
    {
        var user = BuildUser();
        var sessions = new FakeSessions { Active = [BuildSession(user.Id)] };
        var mfa = new FakeMfa();
        var store = new FakeTakeoverStore
        {
            ToConsume = new SessionTakeoverPayload(TenantId, user.Id, ["pwd", "otp"], null),
        };

        var result = await Confirm(store, user, sessions, mfa);

        Assert.Null(result.Value.Tokens!.DeviceToken);
        Assert.Empty(mfa.Added);
    }

    private static Task<Result<LoginResponse>> Confirm(
        FakeTakeoverStore store,
        User user,
        FakeSessions sessions,
        FakeMfa mfa
    ) =>
        TakeoverSessionHandler.Handle(
            new TakeoverSessionCommand(Guid.NewGuid()),
            store,
            new StubUsers(user),
            new StubTenants(BuildTenant()),
            new FakeRoles(),
            new FakeIssuer(),
            sessions,
            mfa,
            new FakeSecureTokens(),
            new RecordingDenylist(),
            new RecordingRevocationPublisher(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            ApplicationAccessTestKit.Off(),
            CancellationToken.None
        );

    // ---- dobles ----

    /// <summary>Política por sesión: las del diccionario ya terminaron con ese motivo; el resto sigue viva.</summary>
    private sealed class PerSessionGate(IReadOnlyDictionary<Guid, string> ended) : ISessionLifetimeGate
    {
        public Task<string?> EndReasonAsync(UserSession session, CancellationToken ct = default) =>
            Task.FromResult(ended.TryGetValue(session.Id, out var reason) ? reason : null);

        public Task<SessionActivityWindow> ActivityWindowAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Invalidate() { }
    }

    /// <summary>Solo lo que toca el takeover: la política del tenant y el alta del dispositivo.</summary>
    private sealed class FakeMfa : IMfaRepository
    {
        public List<TrustedDevice> Added { get; } = [];

        public Task<TenantMfaPolicy?> GetPolicyAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantMfaPolicy?>(null);

        public Task AddTrustedDeviceAsync(TrustedDevice device, CancellationToken ct = default)
        {
            Added.Add(device);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<MfaMethod>> GetMethodsAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MfaMethod?> GetMethodAsync(Guid userId, MfaMethodType type, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MfaMethod?> GetMethodByIdAsync(Guid methodId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddMethodAsync(MfaMethod method, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void RemoveMethod(MfaMethod method) => throw new NotSupportedException();

        public Task AddChallengeAsync(MfaChallenge challenge, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MfaChallenge?> GetChallengeByTicketHashAsync(string ticketHash, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RecoveryCode>> GetRecoveryCodesAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddRecoveryCodesAsync(IEnumerable<RecoveryCode> codes, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void RemoveRecoveryCodes(IEnumerable<RecoveryCode> codes) => throw new NotSupportedException();

        public Task<TrustedDevice?> GetTrustedDeviceByHashAsync(
            string deviceTokenHash,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TrustedDevice>> GetTrustedDevicesAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddPolicyAsync(TenantMfaPolicy policy, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSecureTokens : ISecureTokenService
    {
        public string GenerateToken(int byteLength = 32) => "token";

        public string GenerateNumericCode(int digits = 6) => "123456";

        public string Hash(string rawToken) => rawToken;
    }

    private sealed class FakeSessions : ISessionRepository
    {
        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        public List<UserSession> Active { get; set; } = [];
        public bool RevokeAllCalled { get; private set; }

        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByUserAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>(Active);

        public Task<int> RevokeAllForUserAsync(
            Guid userId,
            string reason,
            Guid? exceptSessionId = null,
            CancellationToken ct = default
        )
        {
            RevokeAllCalled = true;
            return Task.FromResult(Active.Count);
        }

        public Task AddSessionAsync(UserSession session, CancellationToken ct = default) => Task.CompletedTask;

        public Task AddTokenAsync(
            TaxVision.Auth.Domain.RefreshTokens.RefreshToken token,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<UserSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<TaxVision.Auth.Domain.RefreshTokens.RefreshToken?> GetTokenByHashAsync(
            string tokenHash,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public List<Guid> Revoked { get; } = [];

        public Task<int> RevokeSessionAsync(Guid sessionId, string reason, CancellationToken ct = default)
        {
            Revoked.Add(sessionId);
            return Task.FromResult(1);
        }

        public Task<int> RevokeSurfaceTokensAsync(
            Guid sessionId,
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface,
            string reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> HasActiveChainAsync(
            Guid sessionId,
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeIssuer : IAuthSessionIssuer
    {
        public int StartCount { get; private set; }
        public TaxVision.Auth.Domain.RefreshTokens.SessionSurface? LastSurface { get; private set; }

        public Task<IssuedTokens> StartSessionAsync(
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            string? deviceName,
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface,
            CancellationToken ct = default
        )
        {
            StartCount++;
            LastSurface = surface;
            return Task.FromResult(new IssuedTokens("access", "refresh", 900, Guid.NewGuid()));
        }

        public Task<IssuedTokens> JoinSessionAsync(
            UserSession session,
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface surface,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IssuedTokens> RotateAsync(
            TaxVision.Auth.Domain.RefreshTokens.RefreshToken currentToken,
            UserSession session,
            User user,
            string effectiveTimeZoneId,
            IReadOnlyCollection<string> roles,
            IReadOnlyCollection<string> authMethods,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeTakeoverStore : ISessionTakeoverTicketStore
    {
        public int IssueCount { get; private set; }
        public SessionTakeoverPayload? LastIssued { get; private set; }
        public SessionTakeoverPayload? ToConsume { get; set; }

        public Task<Guid> IssueAsync(SessionTakeoverPayload payload, CancellationToken ct = default)
        {
            IssueCount++;
            LastIssued = payload;
            return Task.FromResult(Guid.NewGuid());
        }

        public Task<SessionTakeoverPayload?> ConsumeAsync(Guid ticket, CancellationToken ct = default) =>
            Task.FromResult(ToConsume);
    }

    private sealed class FakeRoles : IRoleRepository
    {
        public Task<IReadOnlyList<UserPermissionDeny>> GetActiveDeniesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserPermissionDeny>>([]);

        public Task<IReadOnlyList<(Guid UserId, Guid TenantId)>> GetUsersWithExpiredDeniesAsync(
            DateTime nowUtc,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<(Guid UserId, Guid TenantId)>>([]);

        public Task<int> RemoveExpiredDeniesAsync(Guid userId, DateTime nowUtc, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>> GetRolesByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>>(
                new Dictionary<Guid, IReadOnlyList<Role>>()
            );

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetDeniedPermissionIdsByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(
                new Dictionary<Guid, IReadOnlyList<Guid>>()
            );

        public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Role>>([]);

        public Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Role?> GetByIdAsync(Guid roleId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Role>> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Role>> GetByIdsAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> roleIds,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(Role role, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> NameExistsAsync(Guid tenantId, string name, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountUsersInRoleAsync(Guid roleId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Permission>> GetPermissionsCatalogAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ReplaceUserRolesAsync(
            Guid userId,
            IReadOnlyCollection<Guid> roleIds,
            Guid? assignedByUserId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task EnsureSystemRolesAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task EnsureSystemRolesCommittedAsync(Guid tenantId, CancellationToken ct = default) =>
            EnsureSystemRolesAsync(tenantId, ct);

        public Task<IReadOnlyList<Guid>> GetDeniedPermissionIdsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task ReplaceUserDeniesAsync(
            Guid userId,
            IReadOnlyCollection<PermissionDenyInput> denies,
            Guid? deniedByUserId,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<Role?> GetSystemRoleAsync(Guid tenantId, string systemRoleName, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingDenylist : IAccessTokenDenylist
    {
        public List<Guid> Denied { get; } = [];

        public Task DenySessionAsync(Guid sessionId, TimeSpan ttl, CancellationToken ct = default)
        {
            Denied.Add(sessionId);
            return Task.CompletedTask;
        }

        public Task<bool> IsSessionDeniedAsync(Guid sessionId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingRevocationPublisher : ISessionRevocationPublisher
    {
        public List<Guid> Published { get; } = [];

        public Task PublishRevokedAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            string reason,
            CancellationToken ct = default
        )
        {
            Published.Add(sessionId);
            return Task.CompletedTask;
        }
    }

    private sealed class StubUsers(User user) : IUserRepository
    {
        public Task<IReadOnlyList<User>> GetActiveStaffForSlotGatingAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<IReadOnlyList<User>> GetActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<PagedResult<TenantOwnerReconciliationResponse>> ListTenantOwnersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<TenantOwnerReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<CustomerPortalAccountReconciliationResponse>> ListPortalAccountsForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CustomerPortalAccountReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<StaffUserReconciliationResponse>> ListStaffUsersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<StaffUserReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<UserDirectoryReconciliationResponse>> ListUsersForDirectoryReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<UserDirectoryReconciliationResponse>([], page, size, 0));

        public Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<User?>(user);

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class ExplodingUsers : IUserRepository
    {
        public Task<IReadOnlyList<User>> GetActiveStaffForSlotGatingAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<IReadOnlyList<User>> GetActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<PagedResult<TenantOwnerReconciliationResponse>> ListTenantOwnersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<TenantOwnerReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<CustomerPortalAccountReconciliationResponse>> ListPortalAccountsForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CustomerPortalAccountReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<StaffUserReconciliationResponse>> ListStaffUsersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<StaffUserReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<UserDirectoryReconciliationResponse>> ListUsersForDirectoryReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<UserDirectoryReconciliationResponse>([], page, size, 0));

        public Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class StubTenants(Tenant tenant) : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<Tenant?>(tenant);

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string subdomain,
            string name,
            TenantKind kind,
            string timeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class ExplodingTenants : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string subdomain,
            string name,
            TenantKind kind,
            string timeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }
}
