namespace TaxVision.PaymentClient.Application.Abstractions;

/// <summary>¿La oficina puede cobrar a sus clientes? Lee solo las proyecciones locales (estado y plan): una
/// oficina suspendida, cerrada o sin plan vigente no cobra. Sin proyección todavía, sí.</summary>
public interface IOfficePaymentAvailability
{
    Task<bool> AcceptsPaymentsAsync(Guid tenantId, CancellationToken ct = default);
}
