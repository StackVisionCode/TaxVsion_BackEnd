namespace TaxVision.Notification.Application.Common;

/// <summary>Por qué el gate de entrega deja pasar o no un aviso a un destinatario.</summary>
public enum DeliveryGateDecision
{
    Allowed,
    RecipientInactive,
    PreferenceOff,
}
