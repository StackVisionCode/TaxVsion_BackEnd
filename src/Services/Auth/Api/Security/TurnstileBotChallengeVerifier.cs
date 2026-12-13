using BuildingBlocks.Web.BotProtection;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Api.Security;

/// <summary>SP-27: Turnstile (pieza de BuildingBlocks) detrás del reto de Auth.</summary>
public sealed class TurnstileBotChallengeVerifier(ITurnstileVerifier verifier, IOptions<TurnstileOptions> options)
    : IBotChallengeVerifier
{
    public bool IsReady => verifier.IsReady;

    public string? SiteKey => verifier.SiteKey;

    public string Action => options.Value.ExpectedAction ?? string.Empty;

    public async Task<BotCheckOutcome> VerifyAsync(string? token, string? clientIp, CancellationToken ct) =>
        await verifier.VerifyAsync(token, clientIp, ct) switch
        {
            TurnstileOutcome.Passed => BotCheckOutcome.Passed,
            TurnstileOutcome.NotConfigured => BotCheckOutcome.NotConfigured,
            TurnstileOutcome.Unavailable => BotCheckOutcome.Unavailable,
            _ => BotCheckOutcome.Rejected,
        };
}
