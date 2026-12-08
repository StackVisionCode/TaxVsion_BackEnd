using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Documents.Application.Abstractions;

namespace TaxVision.Documents.Application.Generations.FileStored;

/// <summary>
/// El archivo generado no cupo en la cuota y CloudStorage lo guarda en espera: la generación sigue en Uploading, pero
/// marcada para que un reintento no vuelva a renderizar. La cierra <see cref="DocumentFileAvailableConsumer"/>.
/// </summary>
public static class DocumentFileHeldForQuotaConsumer
{
    public static async Task Handle(
        FileHeldForQuotaIntegrationEvent evt,
        IDocumentGenerationRepository repository,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<FileHeldForQuotaIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (!string.Equals(evt.RequestingService, IDocumentStorageClient.RequestingService, StringComparison.Ordinal))
            return;

        // La copia de firma no lleva marca: su archivo lo espera Signature.
        var generation = await repository.GetByFileIdAsync(evt.FileId, ct);
        if (generation is null || generation.TenantId != evt.TenantId)
            return;

        if (generation.AwaitStorage(evt.FileId, clock.GetUtcNow().UtcDateTime).IsFailure)
            return;

        await unitOfWork.SaveChangesAsync(ct);
        logger.LogWarning("Generation {GenerationId} waits for storage space ({Reason}).", generation.Id, evt.Reason);
    }
}
