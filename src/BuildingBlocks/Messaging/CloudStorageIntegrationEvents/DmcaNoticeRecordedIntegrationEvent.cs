using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CloudStorageIntegrationEvents;

/// <summary>
/// V2-F8-L10: un operador de plataforma registró un aviso DMCA contra un archivo de la oficina <c>TenantId</c>; el
/// archivo quedó retirado. Avisa al TenantAdmin. Sin nombre de archivo ni datos del reclamante: id y categoría.
/// </summary>
[MessageIdentity("cloudstorage.dmca_notice_recorded.v1")]
public sealed record DmcaNoticeRecordedIntegrationEvent : IntegrationEvent
{
    public required Guid NoticeId { get; init; }
    public required Guid FileId { get; init; }

    /// <summary>Categoría visual del archivo (Documents, Images, Video &amp; Audio, Others).</summary>
    public required string Category { get; init; }

    public required DateTime RecordedAtUtc { get; init; }
}
