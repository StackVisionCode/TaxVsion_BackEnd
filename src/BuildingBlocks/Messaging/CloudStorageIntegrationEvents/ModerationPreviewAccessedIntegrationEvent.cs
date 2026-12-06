using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CloudStorageIntegrationEvents;

/// <summary>
/// V2-F2-L08 (DV2-16): un operador de plataforma abrió la vista previa de un archivo en moderación. Avisa a la oficina
/// dueña (<c>TenantId</c>). Sin nombre de archivo ni contenido: solo el id y la fecha (<c>OccurredOn</c>).
/// </summary>
[MessageIdentity("cloudstorage.moderation_preview.accessed.v1")]
public sealed record ModerationPreviewAccessedIntegrationEvent : IntegrationEvent
{
    public required Guid FileId { get; init; }
}
