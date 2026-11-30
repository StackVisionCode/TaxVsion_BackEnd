using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Publicado por Auth al solicitar un cambio de email. Notification envía el enlace
/// de confirmación a la dirección NUEVA y un aviso a la dirección anterior.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.AuthIntegrationEvents.EmailChangeRequestedIntegrationEvent")]
public sealed record EmailChangeRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }
    public required string CurrentEmail { get; init; }
    public required string NewEmail { get; init; }

    // NOT-04: solo viaja si Auth no pudo cifrar; no se borra para no romper mensajes en cola.
    public string? RawToken { get; init; }

    // NOT-04: el mismo token cifrado (AuthTokenPayloadSchemas). Notification lo prefiere.
    public ProtectedPayload? ProtectedToken { get; init; }

    public required DateTime ExpiresAtUtc { get; init; }

    // CustomerPortal → la confirmación va al portal; staff → CRM. Opcionales para que un mensaje viejo en
    // vuelo durante el deploy siga deserializando (cae al CRM, el destino de antes).
    public string? ActorType { get; init; }
    public string? TenantName { get; init; }
}
