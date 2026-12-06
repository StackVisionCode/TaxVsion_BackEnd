using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Attestations;

public sealed record DraftOperatorNoticeCommand(
    Guid RequestedByUserId,
    string? Text,
    PlatformOperatorStamp? Operator = null
);

public sealed record OperatorNoticeDraftedResponse(Guid Id, string ContentHash);

public sealed record PublishOperatorNoticeCommand(
    Guid NoticeId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record OperatorNoticePublishedResponse(Guid Id, int Version, DateTime PublishedAtUtc);

/// <summary>Redacta una versión del aviso (DV2-22). La auditoría lleva el hash, nunca el texto.</summary>
public static class DraftOperatorNoticeHandler
{
    public static async Task<Result<OperatorNoticeDraftedResponse>> Handle(
        DraftOperatorNoticeCommand command,
        IOperatorNoticeRepository notices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var drafted = OperatorNoticeVersion.Draft(command.Text, command.RequestedByUserId, DateTime.UtcNow);
        if (drafted.IsFailure)
            return Result.Failure<OperatorNoticeDraftedResponse>(drafted.Error);
        var notice = drafted.Value;

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                OperatorAttestationAudit.Drafted,
                OperatorAttestationAudit.NoticeResource,
                notice.Id.ToString()
            )
            {
                After = new { status = notice.Status.ToString(), contentHash = notice.ContentHash },
            }
        );
        if (record.IsFailure)
            return Result.Failure<OperatorNoticeDraftedResponse>(record.Error);

        await notices.AddAsync(notice, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(new OperatorNoticeDraftedResponse(notice.Id, notice.ContentHash));
    }
}

/// <summary>
/// Publica una versión redactada por otra persona, con motivo. El número es el siguiente al último publicado; dos
/// publicaciones a la vez chocan en el índice único. Las solicitudes de firma salen del evento de dominio.
/// </summary>
public static class PublishOperatorNoticeHandler
{
    public static async Task<Result<OperatorNoticePublishedResponse>> Handle(
        PublishOperatorNoticeCommand command,
        IOperatorNoticeRepository notices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var notice = await notices.GetAsync(command.NoticeId, ct);
        if (notice is null)
            return Result.Failure<OperatorNoticePublishedResponse>(OperatorNoticeErrors.NotFound);

        var before = new { status = notice.Status.ToString(), contentHash = notice.ContentHash };
        var version = await notices.GetLatestPublishedVersionAsync(ct) + 1;
        var published = notice.Publish(version, command.RequestedByUserId, command.Reason, DateTime.UtcNow);
        if (published.IsFailure)
            return Result.Failure<OperatorNoticePublishedResponse>(published.Error);

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                OperatorAttestationAudit.Published,
                OperatorAttestationAudit.NoticeResource,
                notice.Id.ToString()
            )
            {
                Reason = notice.PublishReason,
                Before = before,
                After = new
                {
                    status = notice.Status.ToString(),
                    version,
                    contentHash = notice.ContentHash,
                },
            }
        );
        if (record.IsFailure)
            return Result.Failure<OperatorNoticePublishedResponse>(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(new OperatorNoticePublishedResponse(notice.Id, version, notice.PublishedAtUtc!.Value));
    }
}
