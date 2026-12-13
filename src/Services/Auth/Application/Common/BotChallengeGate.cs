using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Application.Common;

/// <summary>Qué hacer con un "forgot password" según el reto.</summary>
public enum ForgotPasswordCheck
{
    Proceed,

    /// <summary>Sin token: el mismo 202 de siempre, sin enviar nada (la app móvil no manda token).</summary>
    SilentlySkip,
    Refuse,
}

public sealed record BotChallengeInfo(bool Enabled, string? SiteKey, string? Action);

/// <summary>
/// SP-27 (D-97): reto anti-bots de la web. El alta y "forgot password" lo exigen siempre; el login, solo tras
/// <see cref="LoginFailuresBeforeChallenge"/> fallos de la cuenta o de la IP. Sin clave (local) no se exige y queda un
/// aviso en el log. Si Cloudflare no responde, falla cerrado. Las rutas de las apps móviles no pasan por aquí.
/// </summary>
public sealed class BotChallengeGate(
    IBotChallengeVerifier verifier,
    IBotChallengeFailureCounter failures,
    ILogger<BotChallengeGate> logger
)
{
    public const int LoginFailuresBeforeChallenge = 3;
    public static readonly Error Required = new("Auth.CaptchaRequired", "Complete the security check and try again.");
    public static readonly Error Unavailable = new(
        "Auth.CaptchaUnavailable",
        "The security check isn't available right now. Try again in a moment."
    );

    private static int _warned;

    public BotChallengeInfo Describe() =>
        verifier.IsReady ? new(true, verifier.SiteKey, verifier.Action) : new(false, null, null);

    public async Task<Result> RequireAsync(string? token, string? ipAddress, CancellationToken ct)
    {
        if (!verifier.IsReady)
        {
            WarnNotConfigured();
            return Result.Success();
        }

        return await VerifyAsync(token, ipAddress, ct);
    }

    public async Task<Result> CheckLoginAsync(string email, string? token, string? ipAddress, CancellationToken ct)
    {
        if (!verifier.IsReady)
        {
            WarnNotConfigured();
            return Result.Success();
        }
        if (!await failures.ReachedAsync(Normalize(email), ipAddress, LoginFailuresBeforeChallenge, ct))
            return Result.Success();

        return await VerifyAsync(token, ipAddress, ct);
    }

    public Task RegisterLoginFailureAsync(string email, string? ipAddress, CancellationToken ct) =>
        failures.RegisterAsync(Normalize(email), ipAddress, ct);

    public Task ResetLoginFailuresAsync(string email, CancellationToken ct) =>
        failures.ResetAccountAsync(Normalize(email), ct);

    public async Task<ForgotPasswordCheck> CheckForgotPasswordAsync(
        string? token,
        string? ipAddress,
        CancellationToken ct
    )
    {
        if (!verifier.IsReady)
        {
            WarnNotConfigured();
            return ForgotPasswordCheck.Proceed;
        }
        if (string.IsNullOrWhiteSpace(token))
            return ForgotPasswordCheck.SilentlySkip;

        return (await VerifyAsync(token, ipAddress, ct)).IsSuccess
            ? ForgotPasswordCheck.Proceed
            : ForgotPasswordCheck.Refuse;
    }

    private async Task<Result> VerifyAsync(string? token, string? ipAddress, CancellationToken ct) =>
        await verifier.VerifyAsync(token, ipAddress, ct) switch
        {
            BotCheckOutcome.Passed => Result.Success(),
            BotCheckOutcome.Unavailable => Result.Failure(Unavailable),
            _ => Result.Failure(Required),
        };

    private void WarnNotConfigured()
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
            logger.LogWarning("Turnstile is not configured: signup, login and forgot password run without the check.");
    }

    private static string Normalize(string email) => email.Trim().ToLowerInvariant();
}
