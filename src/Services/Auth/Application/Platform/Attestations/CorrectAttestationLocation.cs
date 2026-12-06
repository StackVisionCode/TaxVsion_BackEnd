using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Attestations;

public sealed record CorrectAttestationLocationCommand(
    Guid AttestationId,
    Guid RequestedByUserId,
    bool? LocatedInUnitedStates,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Otra persona corrige la ubicación declarada, con motivo (DV2-22). El resto de la firma no cambia.</summary>
public static class CorrectAttestationLocationHandler
{
    public static async Task<Result> Handle(
        CorrectAttestationLocationCommand command,
        IOperatorAttestationRepository attestations,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var attestation = await attestations.GetAsync(command.AttestationId, ct);
        if (attestation is null)
            return Result.Failure(AttestationErrors.NotFound);

        var before = new { locatedInUnitedStates = attestation.LocatedInUnitedStates };
        var corrected = attestation.CorrectLocation(
            command.LocatedInUnitedStates,
            command.Reason,
            command.RequestedByUserId,
            DateTime.UtcNow
        );
        if (corrected.IsFailure)
            return corrected;

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                OperatorAttestationAudit.LocationCorrected,
                OperatorAttestationAudit.AttestationResource,
                attestation.Id.ToString()
            )
            {
                Reason = attestation.LocationCorrectionReason,
                Before = before,
                After = new
                {
                    locatedInUnitedStates = attestation.LocatedInUnitedStates,
                    noticeVersion = attestation.NoticeVersion,
                },
            }
        );
        if (record.IsFailure)
            return Result.Failure(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success();
    }
}
