using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Audit;

namespace TaxVision.Signature.Application.Exports;

/// <summary>
/// Deja la exportación en la cadena de auditoría de cada solicitud incluida, antes de mandar el ZIP. Todas las filas
/// comparten <c>exportId</c>: la oficina ve quién, cuándo, el rango y la cantidad desde cualquiera de ellas.
/// </summary>
public sealed record RecordSignedDocumentsExportCommand(
    Guid TenantId,
    Guid ActorUserId,
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<Guid> RequestIds,
    int DocumentCount
);

public static class RecordSignedDocumentsExportHandler
{
    public static async Task<Result<Guid>> Handle(
        RecordSignedDocumentsExportCommand command,
        IAuditChainAppender audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var exportId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var payload = new
        {
            exportId,
            byUserId = command.ActorUserId,
            fromUtc = command.FromUtc,
            toUtc = command.ToUtc,
            requestCount = command.RequestIds.Count,
            documentCount = command.DocumentCount,
        };

        // Orden fijo: dos exportaciones a la vez toman los candados de la cadena en el mismo orden.
        foreach (var requestId in command.RequestIds.Distinct().Order())
        {
            var appended = await audit.AppendAsync(
                command.TenantId,
                requestId,
                SignatureAuditEventKind.SignedDocumentsExported,
                now,
                payload,
                ct
            );
            if (appended.IsFailure)
                return Result.Failure<Guid>(appended.Error);
        }

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(exportId);
    }
}
