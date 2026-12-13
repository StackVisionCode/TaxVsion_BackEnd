namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Resultado del reto anti-bots. Solo <see cref="Passed"/> deja seguir.</summary>
public enum BotCheckOutcome
{
    Passed,
    Rejected,
    NotConfigured,
    Unavailable,
}

/// <summary>SP-27: verifica el token del reto (Turnstile) que manda la web.</summary>
public interface IBotChallengeVerifier
{
    bool IsReady { get; }

    string? SiteKey { get; }

    string Action { get; }

    Task<BotCheckOutcome> VerifyAsync(string? token, string? clientIp, CancellationToken ct);
}

/// <summary>SP-27: fallos de login por cuenta y por IP que encienden el reto.</summary>
public interface IBotChallengeFailureCounter
{
    Task<bool> ReachedAsync(string email, string? ipAddress, int threshold, CancellationToken ct);

    Task RegisterAsync(string email, string? ipAddress, CancellationToken ct);

    Task ResetAccountAsync(string email, CancellationToken ct);
}
