namespace TaxVision.Signature.Application.Quota;

/// <summary>Puesta al día del resumen de uso que sale cuando vence la regulación.</summary>
public sealed record ScheduledSignatureQuotaMessage(object Message, DateTimeOffset At);
