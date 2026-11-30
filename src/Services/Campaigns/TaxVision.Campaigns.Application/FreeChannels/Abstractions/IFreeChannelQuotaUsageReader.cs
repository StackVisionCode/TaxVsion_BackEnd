namespace TaxVision.Campaigns.Application.FreeChannels.Abstractions;

/// <summary>Lecturas del libro de cuota para el mantenimiento del barrido (todas las oficinas).</summary>
public interface IFreeChannelQuotaUsageReader
{
    /// <summary>Oficinas con alguna reserva de Push o In-App abierta y vencida.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(DateTime nowUtc, CancellationToken ct);

    /// <summary>Oficinas cuyo contador de Push o In-App cambió desde <paramref name="sinceUtc"/>.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct);
}
