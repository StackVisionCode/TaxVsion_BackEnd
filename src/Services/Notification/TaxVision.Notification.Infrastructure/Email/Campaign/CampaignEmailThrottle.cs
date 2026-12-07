using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Infrastructure.Email.Accounts;

namespace TaxVision.Notification.Infrastructure.Email.Campaign;

/// <summary>
/// Throttle de ritmo pareja (singleton) para el email de campaña: reparte los envíos cada
/// <c>60s / MaxPerMinute</c>, reservando un "turno" bajo lock que es consistente entre handlers paralelos.
/// <c>MaxPerMinute &lt;= 0</c> ⇒ sin límite (no espera). El tope se lee en cada turno: se edita en la consola.
/// </summary>
public sealed class CampaignEmailThrottle(ICampaignEmailSettings settings) : ICampaignEmailThrottle
{
    private readonly object _gate = new();
    private DateTime _nextSlotUtc = DateTime.MinValue;

    public async Task WaitTurnAsync(CancellationToken ct = default)
    {
        var perMinute = (await settings.CurrentAsync(ct)).MaxPerMinute;
        if (perMinute <= 0)
            return;

        TimeSpan delay;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var slot = now > _nextSlotUtc ? now : _nextSlotUtc;
            _nextSlotUtc = slot + TimeSpan.FromSeconds(60.0 / perMinute);
            delay = slot - now;
        }

        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, ct);
    }
}
