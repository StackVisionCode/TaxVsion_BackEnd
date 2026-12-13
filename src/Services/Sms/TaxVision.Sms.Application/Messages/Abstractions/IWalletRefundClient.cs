namespace TaxVision.Sms.Application.Messages.Abstractions;

/// <summary>Qué respondió el Wallet al pedir la devolución de un SMS no entregado.</summary>
public enum WalletRefundOutcome
{
    /// <summary>Devuelto ahora o ya devuelto antes (idempotente por mensaje).</summary>
    Refunded,

    /// <summary>El lote todavía no se liquidó: reintentar más tarde.</summary>
    NotSettledYet,

    /// <summary>No hay nada que devolver (no se cobró, o el lote no es un envío individual).</summary>
    NotRefundable,
}

/// <summary>
/// PW-18 (D-39): pide al Wallet que devuelva un SMS cobrado que el proveedor no entregó. Puerto aparte del cobro para
/// no obligar a quien solo reserva y liquida. Lanza si el Wallet no responde (la cola reintenta).
/// </summary>
public interface IWalletRefundClient
{
    Task<WalletRefundOutcome> RefundUnitAsync(
        Guid tenantId,
        string referenceType,
        Guid referenceId,
        Guid unitId,
        DateTime lostAtUtc,
        CancellationToken ct = default
    );
}
