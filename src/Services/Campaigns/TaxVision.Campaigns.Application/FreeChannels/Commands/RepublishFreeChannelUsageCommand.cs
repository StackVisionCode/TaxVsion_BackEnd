using Wolverine;

namespace TaxVision.Campaigns.Application.FreeChannels.Commands;

/// <summary>
/// Republica el uso del mes de Push e In-App de la oficina (al vencer una reserva y una vez al día), para que
/// <c>me/usage</c> se corrija si se perdió un evento. Idempotente: Subscription descarta la secuencia ya vista.
/// </summary>
public sealed record RepublishFreeChannelUsageCommand(Guid TenantId);

public static class RepublishFreeChannelUsageHandler
{
    public static async Task Handle(
        RepublishFreeChannelUsageCommand command,
        FreeChannelQuota quota,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var messages = await quota.RepublishAsync(command.TenantId, ct);
        await messages.PublishAsync(bus);
    }
}
