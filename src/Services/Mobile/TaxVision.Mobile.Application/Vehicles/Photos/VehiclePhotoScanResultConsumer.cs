using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Domain.Vehicles;
using Wolverine;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>
/// Resultado del escaneo de las fotos de vehículo (dueño Customer, carpeta VehiclePhotos). Lo que no es de esa
/// carpeta se ignora sin tocar la base. Toda transición comprueba primero que el archivo es el que espera la
/// referencia, así el orden de llegada y las reentregas no importan.
/// <list type="bullet">
///   <item><description>Available de la pendiente → vigente; después de guardar se pide borrar la anterior.</description></item>
///   <item><description>Available de la vigente → reentrega, no-op.</description></item>
///   <item><description>Available de otro archivo → huérfano (reemplazado, vencido, quitado): se pide su borrado.</description></item>
///   <item><description>Infected / Blocked / ScanFailed / SaveRejected de la pendiente → se descarta; la vigente sigue.</description></item>
///   <item><description>PendingReview de la pendiente → deja de vencer.</description></item>
/// </list>
/// </summary>
public static class VehiclePhotoScanResultConsumer
{
    public static async Task Handle(
        FileAvailableIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        ILogger<Vehicle> logger,
        CancellationToken ct
    )
    {
        if (!VehiclePhotoMessages.IsVehiclePhoto(msg.OwnerType, msg.FolderType) || msg.OwnerId is not { } customerId)
            return;

        using var _ = correlation.Push(CorrelationOf(msg.CorrelationId, msg.EventId));

        var vehicle = await vehicles.FindByPhotoFileAsync(msg.TenantId, customerId, msg.FileId, ct);
        if (vehicle?.Photo.CurrentFileId == msg.FileId)
            return;
        var confirmed = vehicle?.ConfirmPhoto(msg.FileId, clock.GetUtcNow().UtcDateTime);
        if (vehicle is null || confirmed is null || confirmed.IsFailure)
        {
            logger.LogInformation(
                "Vehicle photo {FileId} is no longer referenced; requesting its deletion.",
                msg.FileId
            );
            await PublishDeletionAsync(
                bus,
                msg.TenantId,
                customerId,
                vehicle?.Id ?? customerId,
                [msg.FileId],
                Orphaned,
                correlation
            );
            return;
        }

        await unitOfWork.SaveChangesAsync(ct);
        if (confirmed.Value is { } previous)
            await PublishDeletionAsync(bus, msg.TenantId, customerId, vehicle.Id, [previous], Replaced, correlation);
        logger.LogInformation("Vehicle photo {FileId} confirmed for vehicle {VehicleId}.", msg.FileId, vehicle.Id);
    }

    public static Task Handle(
        FileInfectedDetectedIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        ApplyAsync(
            new PhotoOutcome(msg.TenantId, msg.FileId, msg.OwnerType, msg.OwnerId, msg.FolderType),
            CorrelationOf(msg.CorrelationId, msg.EventId),
            (vehicle, fileId) => vehicle.DiscardPendingPhoto(fileId, VehiclePhotoFailure.Infected),
            vehicles,
            unitOfWork,
            correlation,
            ct
        );

    public static Task Handle(
        FileBlockedByPolicyIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        ApplyAsync(
            new PhotoOutcome(msg.TenantId, msg.FileId, msg.OwnerType, msg.OwnerId, msg.FolderType),
            CorrelationOf(msg.CorrelationId, msg.EventId),
            (vehicle, fileId) => vehicle.DiscardPendingPhoto(fileId, VehiclePhotoFailure.Blocked),
            vehicles,
            unitOfWork,
            correlation,
            ct
        );

    public static Task Handle(
        FileScanFailedIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        ApplyAsync(
            new PhotoOutcome(msg.TenantId, msg.FileId, msg.OwnerType, msg.OwnerId, msg.FolderType),
            CorrelationOf(msg.CorrelationId, msg.EventId),
            (vehicle, fileId) => vehicle.DiscardPendingPhoto(fileId, VehiclePhotoFailure.Rejected),
            vehicles,
            unitOfWork,
            correlation,
            ct
        );

    // En revisión humana: la pendiente no vence; si el revisor aprueba, llega FileAvailable.
    public static Task Handle(
        FilePendingReviewIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        ApplyAsync(
            new PhotoOutcome(msg.TenantId, msg.FileId, msg.OwnerType, msg.OwnerId, msg.FolderType),
            CorrelationOf(msg.CorrelationId, msg.EventId),
            (vehicle, fileId) => vehicle.HoldPendingPhotoForReview(fileId),
            vehicles,
            unitOfWork,
            correlation,
            ct
        );

    // CloudStorage no registró la foto: ese archivo nunca existirá. Solo si lo pidió Mobile.
    public static Task Handle(
        FileSaveRejectedIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        !string.Equals(
            msg.RequestingService,
            VehiclePhotoMessages.RequestingService,
            StringComparison.OrdinalIgnoreCase
        )
            ? Task.CompletedTask
            : ApplyAsync(
                new PhotoOutcome(msg.TenantId, msg.FileId, msg.OwnerType, msg.OwnerId, msg.FolderType),
                CorrelationOf(msg.CorrelationId, msg.EventId),
                (vehicle, fileId) => vehicle.DiscardPendingPhoto(fileId, FailureOfRejection(msg.Reason)),
                vehicles,
                unitOfWork,
                correlation,
                ct
            );

    /// <summary>Cuota llena se distingue para un mensaje neutro; todo lo demás es un rechazo.</summary>
    public static VehiclePhotoFailure FailureOfRejection(string? reason) =>
        reason is not null && reason.Contains("Quota", StringComparison.OrdinalIgnoreCase)
            ? VehiclePhotoFailure.StorageFull
            : VehiclePhotoFailure.Rejected;

    private const string Orphaned = VehiclePhotoMessages.Reasons.Orphaned;
    private const string Replaced = VehiclePhotoMessages.Reasons.Replaced;

    private sealed record PhotoOutcome(
        Guid TenantId,
        Guid FileId,
        string? OwnerType,
        Guid? OwnerId,
        string? FolderType
    );

    private static async Task ApplyAsync(
        PhotoOutcome outcome,
        string correlationId,
        Func<Vehicle, Guid, bool> apply,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (
            !VehiclePhotoMessages.IsVehiclePhoto(outcome.OwnerType, outcome.FolderType)
            || outcome.OwnerId is not { } customerId
        )
            return;

        using var _ = correlation.Push(correlationId);

        var vehicle = await vehicles.FindByPhotoFileAsync(outcome.TenantId, customerId, outcome.FileId, ct);
        if (vehicle is null || !apply(vehicle, outcome.FileId))
            return;
        await unitOfWork.SaveChangesAsync(ct);
    }

    private static ValueTask PublishDeletionAsync(
        IMessageBus bus,
        Guid tenantId,
        Guid customerId,
        Guid referenceId,
        IReadOnlyList<Guid> files,
        string reason,
        ICorrelationContext correlation
    ) =>
        bus.PublishAsync(
            VehiclePhotoMessages.Deletion(tenantId, customerId, referenceId, files, reason, correlation.CorrelationId)
        );

    private static string CorrelationOf(string? correlationId, Guid eventId) =>
        string.IsNullOrWhiteSpace(correlationId) ? eventId.ToString("N") : correlationId;
}
