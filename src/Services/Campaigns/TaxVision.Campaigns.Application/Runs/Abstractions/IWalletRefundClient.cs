namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Qué respondió el Wallet al pedir la devolución de un mensaje no entregado.</summary>
public enum WalletRefundOutcome
{
    /// <summary>Devuelto ahora o ya devuelto antes (idempotente por mensaje).</summary>
    Refunded,

    /// <summary>El run todavía no se liquidó: reintentar más tarde.</summary>
    NotSettledYet,

    /// <summary>No hay nada que devolver (no se cobró).</summary>
    NotRefundable,
}

/// <summary>
/// PW-06 (D-39): pide al Wallet que devuelva un mensaje de campaña cobrado que no se entregó. Puerto aparte del cobro.
/// Lanza si el Wallet no responde (la cola reintenta).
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
