using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Application.Requests.Public;
using TaxVision.Signature.Domain.Requests;
using Wolverine;

namespace TaxVision.Signature.Application.Admin;

/// <summary>Resultado del reseal: documentos que se volvieron a mandar a sellar.</summary>
public sealed record ResealReport(Guid SignatureRequestId, int DocumentCount);

/// <summary>
/// SIG-2: reintento manual del sellado, después de corregir un fallo permanente. Limpia
/// <c>SealingFailedAtUtc</c> y vuelve a publicar <c>SignatureDocumentsReadyForSealing</c>. El sellado salta
/// lo ya sellado, así que repetirlo no duplica nada.
/// </summary>
public sealed record ResealSignatureRequestCommand(
    Guid TenantId,
    Guid SignatureRequestId,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

public static class ResealSignatureRequestHandler
{
    // Reparación hecha: queda en la auditoría de plataforma con motivo y la solicitud.
    public static async Task<Result<ResealReport>> Handle(
        ResealSignatureRequestCommand command,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<ResealSignatureRequestCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, repository, unitOfWork, bus, correlation, logger, ct);
        if (result.IsSuccess)
            await SignatureOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                SignatureOperatorAudit.RequestResealed,
                SignatureOperatorAudit.RequestResource,
                command.SignatureRequestId.ToString(),
                command.TenantId,
                command.Reason,
                new { result.Value.DocumentCount },
                logger
            );
        return result;
    }

    private static async Task<Result<ResealReport>> RunAsync(
        ResealSignatureRequestCommand command,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<ResealSignatureRequestCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (RepairReason.Validate(command.TenantId, tenantRequired: true, command.Reason) is { } invalid)
            return Result.Failure<ResealReport>(invalid);
        logger.LogInformation(
            "Reseal for tenant {TenantId}, request {SignatureRequestId}. Reason: {Reason}",
            command.TenantId,
            command.SignatureRequestId,
            command.Reason.Trim()
        );
        var request = await repository.GetByIdAsync(command.TenantId, command.SignatureRequestId, ct);
        if (request is null)
            return Result.Failure<ResealReport>(
                new Error("Signature.Request.NotFound", "The signature request does not exist.")
            );

        return await ResealAsync(request, unitOfWork, bus, correlation, ct);
    }

    /// <summary>Limpia la marca de fallo y vuelve a pedir el sellado de lo pendiente (también lo usa el reintento).</summary>
    internal static async Task<Result<ResealReport>> ResealAsync(
        SignatureRequest request,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (request.Status != SignatureRequestStatus.Completed)
            return Result.Failure<ResealReport>(
                new Error("Signature.Request.NotCompleted", "Only a completed request can be sealed again.")
            );

        var unsealed = request
            .Documents.Where(document => document.SealedFileId is null)
            .Select(document => document.Id)
            .ToList();
        var missingCertificates = request.GenerateCertificate && !request.AllCertificateArtifactsGenerated();
        if (unsealed.Count == 0 && !missingCertificates)
            return Result.Failure<ResealReport>(
                new Error("Signature.Request.NothingToSeal", "Every document and certificate is already sealed.")
            );

        // Con todo sellado y el certificado pendiente, el sellado lo genera al recibir cualquier documento.
        var documentIds = unsealed.Count > 0 ? unsealed : request.Documents.Select(document => document.Id).ToList();

        request.ClearSealingFailure();
        await unitOfWork.SaveChangesAsync(ct);
        await SubmitSignatureHandler.PublishDocumentsReadyForSealingAsync(
            request,
            documentIds,
            DateTime.UtcNow,
            correlation,
            bus
        );
        return Result.Success(new ResealReport(request.Id, documentIds.Count));
    }
}
