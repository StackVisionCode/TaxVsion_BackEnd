namespace TaxVision.Signature.Application.Quota;

/// <summary>Lecturas del libro para el mantenimiento del job (todas las oficinas).</summary>
public interface ISignatureQuotaUsageReader
{
    /// <summary>Oficinas con alguna reserva de solicitudes abierta y vencida.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(DateTime nowUtc, CancellationToken ct);

    /// <summary>Oficinas cuyo contador de solicitudes cambió desde <paramref name="sinceUtc"/>.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct);
}
