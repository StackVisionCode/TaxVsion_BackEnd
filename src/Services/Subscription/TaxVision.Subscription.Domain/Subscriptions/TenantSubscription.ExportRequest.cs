namespace TaxVision.Subscription.Domain.Subscriptions;

/// <summary>
/// Pedido de exportación de la oficina, que atiende Auth. Mientras espera respuesta el cierre queda congelado; al
/// responder, el plazo se corre por lo que esperó y nunca cierra antes del fin de la liberación. Lo corrido es de este
/// período sin pagar: si la oficina pagó y volvió a caer, no cuenta.
/// </summary>
public sealed partial class TenantSubscription
{
    /// <summary>Último pedido visto; ordena los avisos que llegan desordenados.</summary>
    public DateTime? ExportRequestedAtUtc { get; private set; }

    /// <summary>Null mientras el último pedido espera respuesta.</summary>
    public DateTime? ExportRequestResolvedAtUtc { get; private set; }

    /// <summary>Fin del período que la oficina debía cuando pidió.</summary>
    public DateTime? ExportRequestPeriodEndUtc { get; private set; }

    /// <summary>Segundos que la oficina esperó respuesta: corren el cierre.</summary>
    public long ClosurePausedSeconds { get; private set; }

    public DateTime? ExportReleasedUntilUtc { get; private set; }

    public bool IsExportRequestPending =>
        ExportRequestedAtUtc is not null
        && ExportRequestResolvedAtUtc is null
        && ExportRequestPeriodEndUtc == CurrentPeriodEndUtc;

    /// <summary>Anota el estado del pedido. Devuelve false si el aviso es viejo o ya se aplicó.</summary>
    public bool ApplyExportRequestState(
        DateTime requestedAtUtc,
        DateTime? resolvedAtUtc,
        DateTime? releasedUntilUtc,
        DateTime nowUtc
    )
    {
        if (ExportRequestedAtUtc is { } seen)
        {
            if (requestedAtUtc < seen)
                return false;
            if (requestedAtUtc == seen && (resolvedAtUtc is null || ExportRequestResolvedAtUtc is not null))
                return false;
        }

        // Pagó y volvió a caer: lo que esperó antes ya no cuenta.
        if (ExportRequestPeriodEndUtc != CurrentPeriodEndUtc)
        {
            // El retiro por pago llega con el período ya renovado: solo cierra el pedido.
            var isNew = requestedAtUtc != ExportRequestedAtUtc;
            ClosurePausedSeconds = 0;
            ExportReleasedUntilUtc = null;
            if (isNew)
                ExportRequestPeriodEndUtc = CurrentPeriodEndUtc;
        }

        ExportRequestedAtUtc = requestedAtUtc;
        ExportRequestResolvedAtUtc = resolvedAtUtc;
        if (resolvedAtUtc is { } resolvedAt && ExportRequestPeriodEndUtc == CurrentPeriodEndUtc)
        {
            ClosurePausedSeconds += Math.Max(0, (long)(resolvedAt - requestedAtUtc).TotalSeconds);
            ExportReleasedUntilUtc = releasedUntilUtc;
        }

        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>Corre la fecha de cierre por lo que la oficina esperó y por la liberación vigente.</summary>
    private DateTime ExtendClosure(DateTime closesAtUtc)
    {
        if (ExportRequestPeriodEndUtc is null || ExportRequestPeriodEndUtc != CurrentPeriodEndUtc)
            return closesAtUtc;
        var extended = closesAtUtc.AddSeconds(ClosurePausedSeconds);
        return ExportReleasedUntilUtc > extended ? ExportReleasedUntilUtc.Value : extended;
    }
}
