using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Domain.Projections;

namespace TaxVision.Signature.Application.Projections.CloudStorageEvents;

/// <summary>
/// El archivo no cabe en la cuota y CloudStorage lo guarda en espera: la proyección queda <c>Held</c> para que el
/// sellado espere la firma dibujada en vez de darla por perdida. <c>FileAvailable</c> la completa después.
/// </summary>
public static class FileHeldForQuotaConsumer
{
    public static async Task Handle(
        FileHeldForQuotaIntegrationEvent evt,
        IFileMetadataRefRepository repository,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(RejectedFileProjection.CorrelationOf(evt.CorrelationId, evt.EventId)))
        {
            var existing = await repository.GetByFileIdAsync(evt.TenantId, evt.FileId, ct);
            if (existing is null)
                await repository.AddAsync(FileMetadataRef.ForHeld(evt.TenantId, evt.FileId, evt.Reason), ct);
            else
                existing.MarkHeld(evt.Reason);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
