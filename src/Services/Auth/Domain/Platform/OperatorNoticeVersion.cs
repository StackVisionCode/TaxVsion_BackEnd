using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform.Events;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Texto del aviso §7216 que firma cada operador (DV2-22). Lo redacta una persona y lo publica otra; publicado ya no
/// cambia. El número de versión se asigna al publicar.
/// </summary>
public sealed class OperatorNoticeVersion : AggregateRoot
{
    public const int MinTextLength = 200;
    public const int MaxTextLength = 20_000;

    private OperatorNoticeVersion() { }

    public int? Version { get; private set; }
    public string Text { get; private set; } = default!;
    public string ContentHash { get; private set; } = default!;
    public OperatorNoticeStatus Status { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que redactó el aviso; auditoría.")]
    public Guid AuthorUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que publicó el aviso; auditoría.")]
    public Guid? PublishedByUserId { get; private set; }
    public DateTime? PublishedAtUtc { get; private set; }
    public string? PublishReason { get; private set; }

    public static Result<OperatorNoticeVersion> Draft(string? text, Guid authorUserId, DateTime now)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length is < MinTextLength or > MaxTextLength)
            return Result.Failure<OperatorNoticeVersion>(OperatorNoticeErrors.TextInvalid);
        if (authorUserId == Guid.Empty)
            return Result.Failure<OperatorNoticeVersion>(OperatorNoticeErrors.ActorRequired);

        var notice = new OperatorNoticeVersion
        {
            Text = trimmed,
            ContentHash = HashOf(trimmed),
            Status = OperatorNoticeStatus.Draft,
            AuthorUserId = authorUserId,
            CreatedAtUtc = now,
        };
        notice.SetTenant(PlatformTenant.Id);
        return Result.Success(notice);
    }

    public Result Publish(int version, Guid publisherUserId, string? reason, DateTime now)
    {
        if (Status == OperatorNoticeStatus.Published)
            return Result.Failure(OperatorNoticeErrors.PublishedIsImmutable);
        if (publisherUserId == Guid.Empty)
            return Result.Failure(OperatorNoticeErrors.ActorRequired);
        if (publisherUserId == AuthorUserId)
            return Result.Failure(OperatorNoticeErrors.SelfPublish);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure(parsed.Error);

        Version = version;
        Status = OperatorNoticeStatus.Published;
        PublishedByUserId = publisherUserId;
        PublishedAtUtc = now;
        PublishReason = parsed.Value.Value;
        AddDomainEvent(new OperatorNoticePublished(Id, version, publisherUserId, now));
        return Result.Success();
    }

    // SHA-256 del texto en UTF-8, hexadecimal en minúsculas.
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
