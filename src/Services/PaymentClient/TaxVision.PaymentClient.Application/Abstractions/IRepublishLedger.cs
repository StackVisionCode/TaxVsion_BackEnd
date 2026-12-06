namespace TaxVision.PaymentClient.Application.Abstractions;

/// <summary>Reposiciones ya ejecutadas, por la causa que deja su auditoría (operador + Idempotency-Key).</summary>
public interface IRepublishLedger
{
    /// <summary>Pagos republicados con esa causa; vacío si la petición es nueva.</summary>
    Task<IReadOnlyList<Guid>> FindRepublishedAsync(Guid causationId, CancellationToken ct = default);
}
