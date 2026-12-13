using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SignatureIntegrationEvents;

/// <summary>
/// La retención borró la solicitud. Avisa a quien guarda su <c>SignatureRequestId</c> (Client Forms,
/// Notification) y a CloudStorage, que borra los PDF, el acta y las imágenes de firma.
/// </summary>
[MessageIdentity("signature.request.purged.v1")]
public sealed record SignatureRequestPurgedIntegrationEvent : IntegrationEvent
{
    public required Guid SignatureRequestId { get; init; }
    public required DateTime PurgedAtUtc { get; init; }

    /// <summary>Imágenes de firma de los firmantes; CloudStorage las borra junto con los PDF (CP-16).</summary>
    public IReadOnlyList<Guid> SignatureImageFileIds { get; init; } = [];
}
