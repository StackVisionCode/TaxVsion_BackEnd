using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Application.Privacy;

/// <summary>
/// PB-08 (D-94): el pedido de borrado de un miembro del equipo entra en la bandeja de privacidad de su oficina. Si ya
/// tiene uno abierto no se duplica.
/// </summary>
public static class StaffPrivacyDeletionRequestedConsumer
{
    public static async Task Handle(
        StaffPrivacyDeletionRequestedIntegrationEvent evt,
        IPrivacyRequestRepository repository,
        IUnitOfWork unitOfWork,
        ILogger<StaffPrivacyDeletionRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (await repository.HasOpenStaffRequestAsync(evt.TenantId, evt.UserId, ct))
            return;

        var settings = await repository.GetSettingsAsync(ct);
        var created = PrivacyRequest.ReceiveFromStaff(
            evt.TenantId,
            evt.UserId,
            evt.DisplayName,
            evt.Email,
            evt.Details,
            DateOnly.FromDateTime(evt.RequestedAtUtc),
            settings.RequestDeadlineDays,
            evt.RequestedAtUtc
        );
        if (created.IsFailure)
        {
            logger.LogWarning(
                "Staff deletion request {EventId} was not recorded: {Error}.",
                evt.EventId,
                created.Error.Code
            );
            return;
        }

        await repository.AddAsync(created.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }
}
