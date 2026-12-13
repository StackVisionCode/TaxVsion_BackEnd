using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using Wolverine;

namespace TaxVision.Notification.Infrastructure.Messaging;

internal sealed class SignatureSmsFallbackScheduler(HandlerBus bus) : ISignatureSmsFallbackScheduler
{
    public async Task ScheduleAsync(SignatureSmsFallbackDue check, TimeSpan delay) =>
        await bus.Current.ScheduleAsync(check, delay);
}
