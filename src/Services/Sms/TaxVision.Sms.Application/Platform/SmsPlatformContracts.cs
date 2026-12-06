namespace TaxVision.Sms.Application.Platform;

/// <summary>
/// V2-F8-L08: SMS en la ventana (por fecha de creación). Por estado y por origen: <see cref="System"/> los pide otro
/// servicio (OTP, avisos), <see cref="Staff"/> un empleado y <see cref="Campaign"/> una campaña.
/// <see cref="ChargedToWallet"/> son los cobrados al Wallet; el coste en micros vive en Wallet. Sin números ni textos.
/// Coste de lo que llegó al proveedor: <see cref="Segments"/>, <see cref="EstimatedCostUsd"/> (segmentos × tarifa) y
/// <see cref="ActualCostUsd"/> (precio informado por el proveedor en USD; 0 si no lo informa).
/// </summary>
public sealed record SmsCounts(
    int Total,
    int Pending,
    int Accepted,
    int Delivered,
    int Failed,
    int Undeliverable,
    int Suppressed,
    int OutcomeUnknown,
    int System,
    int Staff,
    int Campaign,
    int ChargedToWallet,
    int Segments = 0,
    decimal EstimatedCostUsd = 0,
    decimal ActualCostUsd = 0
)
{
    public static SmsCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>Una oficina en el resumen global. <see cref="OptOuts"/>: bajas vigentes (stock, sin ventana).</summary>
public sealed record TenantSmsUsage(Guid TenantId, SmsCounts Counts, int OptOuts);

/// <summary>NEW-SMS-02: totales y oficinas ordenadas por envíos.</summary>
public sealed record SmsPlatformSummary(
    DateTime FromUtc,
    DateTime ToUtc,
    SmsCounts Totals,
    int OptOuts,
    IReadOnlyList<TenantSmsUsage> Tenants
);

/// <summary>NEW-SMS-01: resumen de una oficina.</summary>
public sealed record TenantSmsSummary(Guid TenantId, DateTime FromUtc, DateTime ToUtc, SmsCounts Counts, int OptOuts);
