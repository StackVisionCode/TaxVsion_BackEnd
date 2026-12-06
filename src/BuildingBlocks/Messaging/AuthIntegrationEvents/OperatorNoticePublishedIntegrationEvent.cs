using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Auth publicó una versión nueva del aviso de confidencialidad de los operadores (DV2-22). No lleva el texto.
/// </summary>
[MessageIdentity("auth.operator_notice.published.v1")]
public sealed record OperatorNoticePublishedIntegrationEvent : IntegrationEvent
{
    public required Guid NoticeVersionId { get; init; }
    public required int Version { get; init; }
    public required DateTime PublishedAtUtc { get; init; }
}
