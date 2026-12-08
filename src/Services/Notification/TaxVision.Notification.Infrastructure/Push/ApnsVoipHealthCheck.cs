using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaxVision.Notification.Application.Push.Apple;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>Degraded cuando el timbre de iPhone está encendido y la clave no firma. No envía nada.</summary>
public sealed class ApnsVoipHealthCheck(IAppleCallPushSettings settings, ApnsTokenProvider tokens) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (await settings.CurrentAsync(ct) is not { Enabled: true } current)
            return HealthCheckResult.Healthy("iPhone ringing is turned off or not configured.");
        return tokens.Get(current) is null
            ? HealthCheckResult.Degraded("The Apple call key can't sign.")
            : HealthCheckResult.Healthy("iPhone ringing is configured.");
    }
}
