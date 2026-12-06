using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Application.PlatformConsole;

/// <summary>
/// V2-F4-L01: el operador confirmó su autenticador con el token de enrolamiento de la consola. Se le entrega la
/// sesión completa en la MISMA sesión; la cadena restringida se revoca al unir la nueva.
/// </summary>
public sealed record CompletePlatformConsoleEnrollmentCommand(Guid UserId, Guid SessionId);

public static class CompletePlatformConsoleEnrollmentHandler
{
    private static readonly Error InvalidSession = new("Auth.InvalidSession", "The session is not valid.");

    private static readonly Error EnrollmentRequired = new(
        "Auth.MfaEnrollmentRequired",
        "Set up two-factor authentication to continue."
    );

    public static async Task<Result<AuthTokensResponse>> Handle(
        CompletePlatformConsoleEnrollmentCommand command,
        ISessionRepository sessions,
        IUserRepository users,
        ITenantRegistry tenants,
        IRoleRepository roles,
        IMfaRepository mfa,
        IAuthSessionIssuer issuer,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var session = await sessions.GetSessionByIdAsync(command.SessionId, ct);
        if (session is null || !session.IsActive || session.UserId != command.UserId)
            return Result.Failure<AuthTokensResponse>(InvalidSession);

        // Solo una sesión abierta por la consola: la del CRM no se convierte por esta puerta.
        if (!await sessions.HasActiveChainAsync(session.Id, SessionSurface.PlatformConsole, ct))
            return Result.Failure<AuthTokensResponse>(InvalidSession);

        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || !user.IsActive || !MobileSurfacePolicy.Allows(user, SessionSurface.PlatformConsole))
            return Result.Failure<AuthTokensResponse>(InvalidSession);

        var tenant = await tenants.GetByIdAsync(user.TenantId, ct);
        if (tenant is null || !tenant.IsActive)
            return Result.Failure<AuthTokensResponse>(InvalidSession);

        // En la consola el segundo factor es obligatorio siempre.
        if ((await MfaRequirement.DisposeAsync(user, mfa, ct, enforced: true)).MustEnroll)
            return Result.Failure<AuthTokensResponse>(EnrollmentRequired);

        var (roleNames, _) = await UserAccessResolver.ResolveAsync(user, roles, ct);
        var timeZone = UserAccessResolver.EffectiveTimeZone(user, tenant);
        var issued = await issuer.JoinSessionAsync(
            session,
            user,
            timeZone,
            roleNames,
            ["pwd", "totp"],
            SessionSurface.PlatformConsole,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(new AuthTokensResponse(issued.AccessToken, issued.RefreshToken, issued.ExpiresInSeconds));
    }
}
