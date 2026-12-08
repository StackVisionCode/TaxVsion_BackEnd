using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Common;

/// <summary>Regla única para no repetir un push, sobre el último intento registrado.</summary>
internal static class PushAttemptState
{
    // Más que lo que tarda un envío a todos los dispositivos; pasado esto, el Pending es un intento muerto.
    private static readonly TimeSpan PendingInFlight = TimeSpan.FromMinutes(2);

    // Failed no frena el reintento. Un Pending reciente es un envío en curso o recién cortado: pudo salir.
    public static bool MayHaveBeenSent(NotificationLog? attempt, DateTime nowUtc) =>
        attempt?.Status switch
        {
            NotificationStatus.Sent or NotificationStatus.Delivered => true,
            NotificationStatus.Pending => nowUtc - attempt.CreatedAtUtc < PendingInFlight,
            _ => false,
        };
}
