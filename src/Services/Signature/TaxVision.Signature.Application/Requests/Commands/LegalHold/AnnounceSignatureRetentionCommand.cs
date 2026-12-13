using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Limits;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.LegalHold;

/// <summary>
/// PB-11: comando local que avisa a CloudStorage el plazo de conservación y el legal hold de una solicitud. Lo
/// piden el cierre del sellado y el legal hold, después de guardar; se lee el estado ya confirmado.
/// </summary>
public sealed record AnnounceSignatureRetentionCommand(Guid TenantId, Guid SignatureRequestId, string CorrelationId);

public static class AnnounceSignatureRetentionHandler
{
    public static async Task Handle(
        AnnounceSignatureRetentionCommand command,
        ISignatureRequestRepository repository,
        ISignatureLimitsResolver limits,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(command.TenantId, command.SignatureRequestId, ct);
        if (request is null)
            return;

        // Mismo plazo que aplica la purga (años de la oficina, nunca menos que el mínimo del plan).
        var years = (await limits.ResolveAsync(command.TenantId, ct)).RetentionYears;
        await bus.PublishAsync(
            new SignatureRequestRetentionChangedIntegrationEvent
            {
                TenantId = command.TenantId,
                CorrelationId = command.CorrelationId,
                SignatureRequestId = request.Id,
                CompletedAtUtc = request.CompletedAtUtc,
                RetainUntilUtc = request.CompletedAtUtc?.AddYears(years),
                LegalHold = request.LegalHold,
                ChangedAtUtc = DateTime.UtcNow,
            }
        );
    }
}
