namespace TaxVision.Notification.Application.Abstractions;

/// <summary>
/// Prioridad de entrega del push. <see cref="High"/> es lo de siempre (avisos transaccionales); las campañas van en
/// <see cref="Normal"/> para que FCM no degrade la app por abusar de la prioridad alta.
/// </summary>
public enum PushPriority
{
    High,
    Normal,
}
