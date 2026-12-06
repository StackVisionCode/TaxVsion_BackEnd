using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.TenantDomains.Internal.Queries;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.CentralLogin.Commands;

/// <summary>
/// Login de las apps del cliente y del CRM sobre el host compartido de la API. Primera vuelta: email y contraseña,
/// devuelve las oficinas y una referencia efímera. Segunda vuelta: la referencia y la oficina elegida (más el
/// código si la oficina pide MFA). Si la app ya conoce la oficina, la manda en la primera vuelta.
/// <see cref="Surface"/> la pone el controller de cada app; lo que mande el cliente se reemplaza.
/// </summary>
public sealed record MobileSignInCommand(
    string? Email = null,
    string? Password = null,
    Guid? TenantId = null,
    Guid? DiscoverySessionRef = null,
    string? MfaCode = null,
    bool RememberDevice = false,
    string? DeviceName = null,
    string? DeviceToken = null,
    SessionSurface Surface = SessionSurface.Mobile
);

/// <summary>
/// Una oficina del selector. Inv. 05 (APP-PC): <see cref="Availability"/> es <c>Available</c>, <c>Grace</c>,
/// <c>ApplicationNotIncluded</c> u <c>OfficePaused</c>; solo las dos primeras se pueden elegir.
/// </summary>
public sealed record MobileOffice(
    Guid TenantId,
    string Name,
    string Subdomain,
    bool MfaRequired,
    string Availability = nameof(OfficeAvailability.Available),
    string? AlternativeApplication = null,
    DateTime? GraceEndsAtUtc = null
);

/// <summary>
/// O el selector de oficinas, o los tokens de la sesión móvil, o el vale de takeover. Con
/// <see cref="PasswordChangeRequired"/> el token es de cambio obligatorio: la app no abre sesión y ofrece
/// <see cref="PortalUrl"/> (login del portal en el subdominio primario; null si la oficina no tiene uno activo).
/// </summary>
public sealed record MobileSignInResponse(
    bool RequiresTenantSelection,
    Guid? DiscoverySessionRef,
    IReadOnlyList<MobileOffice> Offices,
    string? AccessToken,
    string? RefreshToken,
    int? ExpiresInSeconds,
    bool MfaSetupRequired,
    bool TakeoverRequired,
    string? TakeoverTicket,
    int? TakeoverTicketExpiresInSeconds,
    string? DeviceToken,
    bool PasswordChangeRequired = false,
    string? PortalUrl = null,
    // Inv. 05: estado de la app para esta oficina (aviso de gracia) y caducidad absoluta de la sesión (A10).
    ApplicationAccessView? ApplicationAccess = null,
    DateTime? SessionExpiresAtUtc = null
)
{
    public static MobileSignInResponse ForSelection(Guid reference, IReadOnlyList<MobileOffice> offices) =>
        new(true, reference, offices, null, null, null, false, false, null, null, null);

    public static MobileSignInResponse ForTokens(IssuedTokens tokens, bool mfaSetupRequired, string? deviceToken) =>
        new(
            false,
            null,
            [],
            tokens.AccessToken,
            tokens.RefreshToken,
            tokens.ExpiresInSeconds,
            mfaSetupRequired,
            false,
            null,
            null,
            deviceToken
        );

    public static MobileSignInResponse ForTakeover(Guid ticket, bool mfaSetupRequired, string? deviceToken) =>
        new(
            false,
            null,
            [],
            null,
            null,
            null,
            mfaSetupRequired,
            true,
            ticket.ToString(),
            (int)LockoutPolicy.TakeoverTicketValidity.TotalSeconds,
            deviceToken
        );
}

/// <summary>
/// Caso de uso completo del login móvil. Comparte con el login web los frenos y la autenticación
/// (<see cref="CentralLoginAuthentication"/>), pero no salta de host: materializa la sesión aquí mismo, con
/// superficie de la app, sin vale intermedio. App del cliente: cuentas del portal; app del CRM: staff de la oficina.
/// </summary>
public static class MobileSignInHandler
{
    private static readonly Error HandoffInvalid = new(
        "Auth.HandoffInvalid",
        "The sign-in session is invalid or has expired."
    );

    private static readonly Error SurfaceNotSupported = new(
        "Auth.SurfaceNotSupported",
        "This sign-in does not support that surface."
    );

    // Tipo de cuenta que lista cada app; el actor exacto lo decide MobileSurfacePolicy.
    private static UserAccountKind? AccountKindOf(SessionSurface surface) =>
        surface switch
        {
            SessionSurface.Mobile => UserAccountKind.Portal,
            SessionSurface.CrmMobile => UserAccountKind.Staff,
            _ => null,
        };

    public static async Task<Result<MobileSignInResponse>> Handle(
        MobileSignInCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IPasswordHasher hasher,
        IMfaRepository mfa,
        IDiscoverySessionStore discoverySessions,
        ITotpService totp,
        ISecretProtector protector,
        ISecureTokenService secureTokens,
        ILoginThrottler throttler,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        ISessionRepository sessions,
        ISessionTakeoverTicketStore takeoverTickets,
        ISessionLifetimeGate lifetime,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IOptions<MfaOptions> mfaOptions,
        ITenantDomainRepository domains,
        IPlatformSettings platform,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        if (AccountKindOf(command.Surface) is not { } accountKind)
            return Result.Failure<MobileSignInResponse>(SurfaceNotSupported);

        var reference = command.DiscoverySessionRef;

        // Primera vuelta: contraseña contra las oficinas del email, solo cuentas del tipo de la app.
        if (reference is null)
        {
            if (string.IsNullOrWhiteSpace(command.Email) || string.IsNullOrWhiteSpace(command.Password))
                return Result.Failure<MobileSignInResponse>(
                    new Error("Auth.MobileCredentialsRequired", "Email and password are required.")
                );

            var discovered = await DiscoverAsync(
                command,
                accountKind,
                users,
                tenants,
                hasher,
                mfa,
                discoverySessions,
                secureTokens,
                throttler,
                audit,
                request,
                correlation,
                unitOfWork,
                mfaOptions.Value.Enforced,
                applicationAccess,
                ct
            );
            if (discovered.IsFailure)
                return Result.Failure<MobileSignInResponse>(discovered.Error);
            if (command.TenantId is null)
                return discovered;
            reference = discovered.Value.DiscoverySessionRef;
        }

        if (command.TenantId is not { } tenantId)
            return Result.Failure<MobileSignInResponse>(
                new Error("Auth.MobileTenantRequired", "TenantId is required to complete sign-in.")
            );

        return await CompleteAsync(
            command,
            accountKind,
            reference!.Value,
            tenantId,
            users,
            tenants,
            mfa,
            discoverySessions,
            totp,
            protector,
            secureTokens,
            roles,
            issuer,
            sessions,
            takeoverTickets,
            lifetime,
            audit,
            request,
            correlation,
            unitOfWork,
            domains,
            platform,
            applicationAccess,
            ct
        );
    }

    /// <summary>Login del portal en el subdominio primario de la oficina (D-04: sin fallback; sin host, null).</summary>
    public static async Task<string?> PortalLoginUrlAsync(
        Guid tenantId,
        ITenantDomainRepository domains,
        IPlatformSettings platform,
        CancellationToken ct
    )
    {
        var primary = GetTenantPrimaryHostHandler.PickPrimarySubdomain(await domains.GetByTenantAsync(tenantId, ct));
        return primary?.SubdomainSlug is { } slug
            ? $"https://{platform.Current.TenantHost(slug)}/portal/client/auth/login"
            : null;
    }

    private static async Task<Result<MobileSignInResponse>> DiscoverAsync(
        MobileSignInCommand command,
        UserAccountKind accountKind,
        IUserRepository users,
        ITenantRegistry tenants,
        IPasswordHasher hasher,
        IMfaRepository mfa,
        IDiscoverySessionStore discoverySessions,
        ISecureTokenService secureTokens,
        ILoginThrottler throttler,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        bool mfaEnforced,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        var email = command.Email!.Trim().ToLowerInvariant();
        var gate = await CentralLoginAuthentication.CheckThrottleAsync(throttler, request, email, accountKind, ct);
        if (gate.Throttled is { } throttled)
            return Result.Failure<MobileSignInResponse>(throttled);

        var (offices, platformAdminMatched) = await CentralLoginAuthentication.AuthenticateAsync(
            email,
            command.Password!,
            gate.Kinds,
            command.DeviceToken,
            command.Surface,
            users,
            tenants,
            hasher,
            mfa,
            secureTokens,
            mfaEnforced,
            applicationAccess,
            ct
        );
        if (offices.Count == 0)
            return Result.Failure<MobileSignInResponse>(
                await CentralLoginAuthentication.FailAsync(
                    email,
                    gate.Kinds,
                    platformAdminMatched ? "mobile_platform_admin" : "mobile_no_match",
                    throttler,
                    audit,
                    request,
                    correlation,
                    unitOfWork,
                    ct
                )
            );

        await throttler.ResetEmailFailuresAsync(email, accountKind, ct);

        // Una sola oficina y no disponible: el motivo de negocio directo (ya tras la contraseña).
        if (offices is [{ Access.CanSignIn: false } blocked])
            return Result.Failure<MobileSignInResponse>(blocked.Access.Denial!);

        // Siempre se devuelve el selector, aunque haya una oficina: la app guarda la elegida.
        var reference = await discoverySessions.StoreAsync(
            new DiscoverySession(
                offices
                    .Select(o => new DiscoveredOffice(
                        o.TenantId,
                        o.UserId,
                        o.ChallengeRequired,
                        o.MustEnroll,
                        o.AccountKind,
                        o.Access.Availability
                    ))
                    .ToList()
            ),
            ct
        );
        return Result.Success(
            MobileSignInResponse.ForSelection(
                reference,
                offices
                    .Select(o => new MobileOffice(
                        o.TenantId,
                        o.TenantName,
                        o.Subdomain,
                        o.ChallengeRequired,
                        o.Access.Availability.ToString(),
                        o.Access.AlternativeApplication,
                        o.Access.GraceEndsAtUtc
                    ))
                    .ToList()
            )
        );
    }

    private static async Task<Result<MobileSignInResponse>> CompleteAsync(
        MobileSignInCommand command,
        UserAccountKind accountKind,
        Guid reference,
        Guid tenantId,
        IUserRepository users,
        ITenantRegistry tenants,
        IMfaRepository mfa,
        IDiscoverySessionStore discoverySessions,
        ITotpService totp,
        ISecretProtector protector,
        ISecureTokenService secureTokens,
        IRoleRepository roles,
        IAuthSessionIssuer issuer,
        ISessionRepository sessions,
        ISessionTakeoverTicketStore takeoverTickets,
        ISessionLifetimeGate lifetime,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        ITenantDomainRepository domains,
        IPlatformSettings platform,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        // Peek, no consume: si el código falla, el cliente reintenta dentro de la ventana.
        var session = await discoverySessions.PeekAsync(reference, ct);
        // La oficina tiene que estar en el set que la contraseña ya validó, y ser una cuenta del tipo de la app.
        var office = session?.Offices.FirstOrDefault(o => o.TenantId == tenantId && o.AccountKind == accountKind);
        if (office is null)
            return Result.Failure<MobileSignInResponse>(HandoffInvalid);

        // Inv. 05: oficina en pausa o sin la app → motivo de negocio antes de verificar el código.
        if (await UnavailableAsync(office, command.Surface, users, applicationAccess, ct) is { } unavailable)
            return Result.Failure<MobileSignInResponse>(unavailable);

        // El código tiene tope por cuenta: bloqueada, ni el código correcto pasa hasta que venza.
        var now = DateTime.UtcNow;
        var challenged = office.ChallengeRequired ? await users.GetByIdAsync(office.UserId, ct) : null;
        if (CentralMfaAttempts.Blocked(challenged, now) is { } lockedOut)
            return Result.Failure<MobileSignInResponse>(lockedOut);

        MfaCodeCheck? codeCheck = office.ChallengeRequired
            ? await MfaCodeVerifier.VerifyAsync(office.UserId, command.MfaCode, mfa, totp, protector, secureTokens, ct)
            : null;
        if (codeCheck == MfaCodeCheck.Invalid)
        {
            CentralMfaAttempts.RegisterFailure(challenged, now);
            await audit.AddAsync(
                Audit(office.TenantId, office.UserId, AuthAuditAction.MfaFailed, false, request, correlation, null),
                ct
            );
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Failure<MobileSignInResponse>(
                new Error("Auth.MfaInvalid", "MFA code is invalid or expired.")
            );
        }

        CentralMfaAttempts.RegisterSuccess(challenged);

        // La referencia vive 60 s: tenant y usuario se revalidan antes de emitir.
        var tenant = await tenants.GetByIdAsync(office.TenantId, ct);
        var user = await users.GetByIdAsync(office.UserId, ct);
        if (
            tenant is not { IsActive: true }
            || user is null
            || user.TenantId != office.TenantId
            || !user.IsActive
            || !MobileSurfacePolicy.Allows(user, command.Surface)
            || BillingAccessPolicy.IsBlockedForBilling(tenant, user.ActorType)
        )
            return Result.Failure<MobileSignInResponse>(HandoffInvalid);

        await discoverySessions.ConsumeAsync(reference, ct);

        // Un código de recuperación no marca el dispositivo: solo un TOTP real.
        var deviceToken =
            command.RememberDevice && codeCheck == MfaCodeCheck.Totp
                ? await TrustedDeviceIssuer.IssueAsync(
                    office.TenantId,
                    office.UserId,
                    mfa,
                    secureTokens,
                    audit,
                    request,
                    correlation,
                    ct
                )
                : null;

        string[] authMethods = codeCheck is null ? ["pwd"] : ["pwd", "otp"];
        var outcome = await SessionEstablishment.IssueOrRequireTakeoverAsync(
            user,
            tenant,
            authMethods,
            command.DeviceName,
            mustEnrollMfa: office.MustEnroll,
            command.Surface,
            roles,
            issuer,
            sessions,
            takeoverTickets,
            lifetime,
            ct
        );

        await audit.AddAsync(
            Audit(
                user.TenantId,
                user.Id,
                AuthAuditAction.LoginSucceeded,
                true,
                request,
                correlation,
                AuditDetails(command.Surface, outcome.TakeoverRequired)
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        var response = outcome.TakeoverRequired
            ? MobileSignInResponse.ForTakeover(outcome.TakeoverTicket!.Value, office.MustEnroll, deviceToken)
            : MobileSignInResponse.ForTokens(outcome.Tokens!, office.MustEnroll, deviceToken) with
            {
                SessionExpiresAtUtc = PlatformSessionPolicy.MobileSessionExpiresAtUtc(DateTime.UtcNow),
            };
        response = response with { ApplicationAccess = await applicationAccess.ViewAsync(user, command.Surface, ct) };
        // Cambio obligatorio (03 §9.3): el cliente lo hace en el portal web de la oficina; el staff, en el CRM.
        if (PasswordChangeRequirement.Applies(user, command.Surface))
            response = response with
            {
                PasswordChangeRequired = true,
                PortalUrl =
                    command.Surface == SessionSurface.Mobile
                        ? await PortalLoginUrlAsync(user.TenantId, domains, platform, ct)
                        : null,
            };
        return Result.Success(response);
    }

    // El cliente conserva "mobile" en la auditoría; la app del CRM se distingue.
    private static string AuditDetails(SessionSurface surface, bool takeoverRequired)
    {
        var method = surface == SessionSurface.CrmMobile ? "crm_mobile" : "mobile";
        return takeoverRequired
            ? $$"""{"method":"{{method}}","takeoverRequired":true}"""
            : $$"""{"method":"{{method}}"}""";
    }

    private static async Task<Error?> UnavailableAsync(
        DiscoveredOffice office,
        SessionSurface surface,
        IUserRepository users,
        ApplicationAccessGate applicationAccess,
        CancellationToken ct
    )
    {
        if (office.Availability == OfficeAvailability.OfficePaused)
            return BillingAccessPolicy.SubscriptionInactive;
        var user = await users.GetByIdAsync(office.UserId, ct);
        return user is null ? null : await applicationAccess.CheckAsync(user, surface, "mobile_sign_in", ct);
    }

    private static AuthAuditLog Audit(
        Guid tenantId,
        Guid userId,
        string action,
        bool succeeded,
        IRequestContext request,
        ICorrelationContext correlation,
        string? detailsJson
    ) =>
        AuthAuditLog.Record(
            tenantId,
            userId,
            action,
            succeeded,
            request.IpAddress,
            request.UserAgent,
            correlation.CorrelationId,
            detailsJson: detailsJson
        );
}
