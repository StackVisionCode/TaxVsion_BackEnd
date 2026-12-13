using TaxVision.Notification.Application.Common;

namespace TaxVision.Notification.Application.Abstractions;

public interface ISignatureSmsFallbackScheduler
{
    Task ScheduleAsync(SignatureSmsFallbackDue check, TimeSpan delay);
}
