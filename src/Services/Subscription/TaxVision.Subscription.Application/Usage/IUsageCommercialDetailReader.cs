namespace TaxVision.Subscription.Application.Usage;

/// <summary>Lee el desglose comercial de las claves de una oficina. Vacío si no tiene suscripción.</summary>
public interface IUsageCommercialDetailReader
{
    Task<IReadOnlyDictionary<string, UsageCommercialDetail>> ReadAsync(Guid tenantId, CancellationToken ct = default);
}
