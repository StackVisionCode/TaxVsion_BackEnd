using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Tests.Application;

public sealed class ReauthenticateHandlerTests
{
    private const string Password = "secret";
    private const string TotpCode = "654321";

    [Fact]
    public async Task The_right_password_issues_an_elevated_token_for_the_same_session_and_surface()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();

        var result = await HandleAsync(world, sessionId, Password, surface: SessionSurface.Account);

        Assert.True(result.IsSuccess);
        var (issuedSid, surface, reauthAt, methods, _) = world.Jwt.Issued[^1];
        Assert.Equal(sessionId, issuedSid);
        Assert.Equal(SessionSurface.Account, surface);
        Assert.Equal(result.Value.ReauthenticatedAtUtc, reauthAt);
        Assert.Equal(new[] { "pwd" }, methods);
        Assert.Contains(world.Audit.Logs, log => log.Action == AuthAuditAction.Reauthenticated && log.Success);
    }

    [Fact]
    public async Task A_wrong_password_fails_without_ending_the_session_and_counts_toward_lockout()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();

        var result = await HandleAsync(world, sessionId, "nope");

        Assert.Equal("Auth.ReauthenticationFailed", result.Error.Code);
        Assert.Equal(1, world.Admin.FailedLoginCount);
        Assert.True((await world.Sessions.GetSessionByIdAsync(sessionId))!.IsActive);
        Assert.Contains(world.Audit.Logs, log => log.Action == AuthAuditAction.ReauthenticationFailed && !log.Success);
    }

    // I-2: la contraseña de una cuenta asegurada no sirve para el step-up ni suma al bloqueo.
    [Fact]
    public async Task The_password_of_a_secured_account_does_not_reauthenticate()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        world.Admin.Secure();

        var result = await HandleAsync(world, sessionId, Password);

        Assert.Equal("Auth.ReauthenticationFailed", result.Error.Code);
        Assert.Equal(0, world.Admin.FailedLoginCount);
    }

    [Fact]
    public async Task Repeated_failures_lock_the_account_and_report_the_wait()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        for (var attempt = 0; attempt < LockoutPolicy.MaxFailedAttempts; attempt++)
            await HandleAsync(world, sessionId, "nope");

        var result = await HandleAsync(world, sessionId, Password);

        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.True(result.Error.RetryAfterSeconds > 0);
    }

    [Fact]
    public async Task With_an_authenticator_app_the_code_is_asked_for_before_counting_anything()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        var mfa = WithTotp(world);

        var result = await HandleAsync(world, sessionId, Password, mfa: mfa);

        Assert.Equal("Auth.MfaCodeRequired", result.Error.Code);
        Assert.Equal(0, world.Admin.FailedLoginCount);
    }

    /// <summary>
    /// El step-up sigue el MISMO interruptor que el login (`Mfa:Enforced`). Antes miraba solo si
    /// había un TOTP confirmado: en desarrollo local, donde el login no pide segundo factor, el
    /// step-up igual lo exigía y era imposible completarlo — el 400 llegaba como
    /// `Auth.MfaCodeRequired` y la pantalla del Account lo mostraba como un error genérico.
    /// </summary>
    [Fact]
    public async Task With_mfa_not_enforced_the_step_up_does_not_ask_for_a_code()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        var mfa = WithTotp(world);

        var result = await HandleAsync(world, sessionId, Password, mfa: mfa, mfaEnforced: false);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task With_an_authenticator_app_a_wrong_code_fails_and_the_right_one_elevates()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        var mfa = WithTotp(world);

        var wrong = await HandleAsync(world, sessionId, Password, "000000", mfa);
        var right = await HandleAsync(world, sessionId, Password, TotpCode, mfa);

        Assert.Equal("Auth.ReauthenticationFailed", wrong.Error.Code);
        Assert.True(right.IsSuccess);
        Assert.Equal(new[] { "pwd", "totp" }, world.Jwt.Issued[^1].AuthMethods);
    }

    [Fact]
    public async Task A_closed_session_cannot_be_elevated()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        await world.Sessions.RevokeSessionAsync(sessionId, "user_logout");

        var result = await HandleAsync(world, sessionId, Password);

        Assert.Equal("Auth.SessionRevoked", result.Error.Code);
    }

    // SR-08: el step-up emite con las mismas marcas restringidas que AuthSessionIssuer (defensa en profundidad).
    [Fact]
    public async Task A_pending_password_change_keeps_the_restricted_mark_on_the_elevated_token()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        world.Admin.RequireChange();

        var result = await HandleAsync(world, sessionId, Password, mfa: WithTotp(world), code: TotpCode);

        Assert.True(result.IsSuccess);
        Assert.True(world.Jwt.PasswordChangeOnly[^1]);
        Assert.False(world.Jwt.Issued[^1].MfaEnrollmentOnly);
    }

    [Fact]
    public async Task A_pending_mfa_enrollment_keeps_the_enrollment_mark_on_the_elevated_token()
    {
        var world = new AccountSessionFixture();
        world.Admin.EnableMfa(); // activa y sin método: sigue pendiente de configurar
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();

        var result = await HandleAsync(world, sessionId, Password);

        Assert.True(result.IsSuccess);
        Assert.True(world.Jwt.Issued[^1].MfaEnrollmentOnly);
        Assert.False(world.Jwt.PasswordChangeOnly[^1]);
    }

    // Inv. 05: el step-up emite un token nuevo, así que pasa por la misma puerta que el login.
    [Fact]
    public async Task An_application_the_office_does_not_have_cannot_be_elevated()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();

        var limits = new InMemoryPlanLimitsStore();
        limits.Set(world.Admin.TenantId, crmMobile: false);

        var result = await HandleAsync(
            world,
            sessionId,
            Password,
            surface: SessionSurface.CrmMobile,
            mfaEnforced: false,
            gate: ApplicationAccessTestKit.Gate(limits)
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.ApplicationAccessNotIncluded", result.Error.Code);
    }

    // CP-08 (D-45): el administrador de la oficina cerrada confirma su identidad para exportar, y sigue solo exportando.
    [Fact]
    public async Task The_admin_of_a_closed_office_in_its_window_elevates_an_export_only_token()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        Close(world, DateTime.UtcNow.AddDays(30));

        var result = await HandleAsync(world, sessionId, Password, mfaEnforced: false, gate: ExportGate());

        Assert.True(result.IsSuccess);
        Assert.True(world.Jwt.ExportOnly[^1]);
    }

    [Fact]
    public async Task A_closed_office_out_of_its_window_cannot_be_elevated()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        Close(world, DateTime.UtcNow.AddDays(-1));

        var result = await HandleAsync(world, sessionId, Password, mfaEnforced: false, gate: ExportGate());

        Assert.Equal("Tenant.Inactive", result.Error.Code);
    }

    private static void Close(AccountSessionFixture world, DateTime windowEndsAtUtc)
    {
        world.Tenant.SetActive(false);
        world.Tenant.SetExportWindow(windowEndsAtUtc);
    }

    private static ApplicationAccessGate ExportGate() =>
        ApplicationAccessTestKit.Gate(
            exportWindow: new ClosedTenantExportWindow(Options.Create(new ClosedTenantExportOptions { Enabled = true }))
        );

    [Fact]
    public async Task The_account_surface_never_gets_restricted_marks()
    {
        var world = new AccountSessionFixture();
        var (sessionId, _) = await world.StartWorkspaceSessionAsync();
        world.Admin.RequireChange();

        var result = await HandleAsync(world, sessionId, Password, surface: SessionSurface.Account);

        Assert.True(result.IsSuccess);
        Assert.False(world.Jwt.PasswordChangeOnly[^1]);
        Assert.False(world.Jwt.Issued[^1].MfaEnrollmentOnly);
    }

    private static FakeMfaRepository WithTotp(AccountSessionFixture world)
    {
        var method = MfaMethod.Create(world.Tenant.Id, world.Admin.Id, MfaMethodType.Totp, "totp-secret", null).Value;
        method.Confirm();
        world.Admin.EnableMfa();
        return new FakeMfaRepository([method]);
    }

    private static Task<Result<ReauthenticateResponse>> HandleAsync(
        AccountSessionFixture world,
        Guid sessionId,
        string password,
        string? code = null,
        FakeMfaRepository? mfa = null,
        SessionSurface surface = SessionSurface.Workspace,
        // El step-up sigue el mismo interruptor que el login. Por defecto EXIGIDO, que es como
        // corre producción; los tests que prueban el apagado lo pasan en false.
        bool mfaEnforced = true,
        ApplicationAccessGate? gate = null
    ) =>
        ReauthenticateHandler.Handle(
            new ReauthenticateCommand(world.Admin.Id, sessionId, surface, password, code),
            world.Users,
            new NoUserLoginLock(),
            world.Tenants,
            world.Sessions,
            world.Roles,
            new PrefixPasswordHasher(),
            mfa ?? new FakeMfaRepository([]),
            Options.Create(new MfaOptions { Enforced = mfaEnforced }),
            new FixedTotpService(),
            new PlainSecretProtector(),
            world.TokenService,
            world.Jwt,
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            new FakeMessageBus(),
            gate ?? ApplicationAccessTestKit.Gate(),
            CancellationToken.None
        );

    /// <summary>El fixture guarda "hashed:secret" como hash de la contraseña "secret".</summary>
    private sealed class PrefixPasswordHasher : IPasswordHasher
    {
        public bool NeedsRehash(string hash) => false;

        public string Hash(string password) => $"hashed:{password}";

        public bool Verify(string password, string hash) => hash == Hash(password);
    }

    private sealed class FixedTotpService : ITotpService
    {
        public long? MatchStep(string base32Secret, string code, DateTime utcNow) =>
            ValidateCode(base32Secret, code, utcNow) ? (long)(utcNow - DateTime.UnixEpoch).TotalSeconds / 30 : null;

        public string GenerateSecret() => throw new NotSupportedException();

        public string BuildOtpAuthUri(string accountName, string base32Secret, string issuer) =>
            throw new NotSupportedException();

        public bool ValidateCode(string base32Secret, string code, DateTime utcNow) => code == TotpCode;
    }

    private sealed class PlainSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
        {
            plaintext = protectedValue ?? string.Empty;
            failure = SecretUnprotectFailure.None;
            return protectedValue is not null;
        }
    }

    private sealed class FakeMfaRepository(IReadOnlyList<MfaMethod> methods) : IMfaRepository
    {
        public Task<IReadOnlyList<MfaMethod>> GetMethodsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult(methods);

        public Task<IReadOnlyList<RecoveryCode>> GetRecoveryCodesAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RecoveryCode>>([]);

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

        public Task AddRecoveryCodesAsync(IEnumerable<RecoveryCode> codes, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void RemoveRecoveryCodes(IEnumerable<RecoveryCode> codes) => throw new NotSupportedException();

        public Task<TrustedDevice?> GetTrustedDeviceByHashAsync(
            string deviceTokenHash,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TrustedDevice>> GetTrustedDevicesAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddTrustedDeviceAsync(TrustedDevice device, CancellationToken ct = default) =>
            throw new NotSupportedException();

        /// <summary>
        /// Sin política propia del tenant: `MfaRequirement` cae entonces al default por actor type
        /// (TenantAdmin/PlatformAdmin lo exigen). La consulta el step-up desde que respeta el mismo
        /// interruptor que el login.
        /// </summary>
        public Task<TenantMfaPolicy?> GetPolicyAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantMfaPolicy?>(null);

        public Task AddPolicyAsync(TenantMfaPolicy policy, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
