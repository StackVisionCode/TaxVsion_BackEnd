using Wolverine;

namespace TaxVision.Signature.Application.Quota;

public static class PublishSignatureUsageSummaryHandler
{
    public static async Task Handle(
        PublishSignatureUsageSummaryCommand command,
        SignatureRequestQuota quota,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var messages = await quota.SummaryAsync(command, ct);
        await messages.PublishAsync(bus);
    }
}
