using Wolverine;

namespace TaxVision.Signature.Application.Quota;

/// <summary>Mensajes que deja un cambio de la cuota: los que salen ya y las puestas al día programadas.</summary>
public sealed record SignatureQuotaMessages(
    IReadOnlyList<object> Now,
    IReadOnlyList<ScheduledSignatureQuotaMessage> Later
)
{
    public static SignatureQuotaMessages Empty { get; } = new([], []);

    /// <summary>Se llama después de guardar: salen por el outbox del handler.</summary>
    public async Task PublishAsync(IMessageBus bus)
    {
        foreach (var message in Now)
            await bus.PublishAsync(message);
        foreach (var later in Later)
            await bus.PublishAsync(later.Message, new DeliveryOptions { ScheduledTime = later.At });
    }
}
