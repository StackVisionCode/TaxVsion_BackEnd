using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Platform.Events;

/// <summary>Se publicó una versión del aviso de confidencialidad de los operadores. No lleva el texto.</summary>
public sealed record OperatorNoticePublished(Guid NoticeVersionId, int Version, Guid PublishedByUserId, DateTime AtUtc)
    : IDomainEvent;
