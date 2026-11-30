using Wolverine;

namespace TaxVision.Campaigns.Application.FreeChannels.Commands;

/// <summary>
/// CMP-014: el run se rechazó antes de enviar (fondos, Wallet caído, campaña archivada): su cuota de Push e In-App
/// vuelve entera. Sin reserva es un no-op.
/// </summary>
public sealed record ReleaseFreeChannelQuotaCommand(Guid TenantId, Guid RunId);

public static class ReleaseFreeChannelQuotaHandler
{
    public static async Task Handle(
        ReleaseFreeChannelQuotaCommand command,
        FreeChannelQuota quota,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var messages = await quota.ReleaseAsync(command.TenantId, command.RunId, ct);
        await messages.PublishAsync(bus);
    }
}
