using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Application.Abstractions;

namespace TaxVision.Postmaster.Application.Purge;

/// <summary>
/// D-82 (PB-07): anonimiza los envíos al cliente borrado y acusa a Customer en la misma transacción (outbox).
/// Idempotente: un reintento ya no encuentra las direcciones.
/// </summary>
public static class PostmasterCustomerErasureConsumer
{
    /// <summary>El pedido llegó sin correos (reintento o evento anterior): no se pudo buscar nada.</summary>
    public const string EmailsNotProvided = "EmailsNotProvided";

    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent msg,
        IPostmasterCustomerErasure participant,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<IPostmasterCustomerErasure> logger,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id || msg.TenantId == Guid.Empty || msg.CustomerId == Guid.Empty)
        {
            logger.LogWarning("Customer erasure {ErasureId} ignored: invalid tenant or customer.", msg.ErasureId);
            return null;
        }

        if (msg.CustomerEmails is null && msg.SharedCustomerEmails is null)
        {
            logger.LogWarning(
                "Customer erasure {ErasureId} attempt {Attempt} came without emails; no sent email was changed.",
                msg.ErasureId,
                msg.Attempt
            );
            return CustomerErasureAcknowledgement.For(
                msg,
                participant.Service,
                new CustomerErasureOutcome(0, 0, Retained: [EmailsNotProvided]),
                clock.GetUtcNow().UtcDateTime
            );
        }

        var outcome = await participant.EraseAsync(
            msg.TenantId,
            msg.CustomerEmails ?? [],
            msg.SharedCustomerEmails ?? [],
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Customer erasure {ErasureId} attempt {Attempt}: anonymized {AnonymizedRecords} Postmaster row(s).",
            msg.ErasureId,
            msg.Attempt,
            outcome.AnonymizedRecords
        );
        return CustomerErasureAcknowledgement.For(msg, participant.Service, outcome, clock.GetUtcNow().UtcDateTime);
    }
}
