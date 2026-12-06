namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Consultas de la cuenta de emergencia (SEC-04) en la oficina de plataforma.</summary>
public interface IBreakGlassAccounts
{
    /// <summary>Operadores de plataforma con la cuenta activa: destinatarios de los avisos.</summary>
    Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct);

    /// <summary>Cuentas de emergencia activas cuya caducidad ya pasó.</summary>
    Task<IReadOnlyList<Guid>> GetExpiredActiveAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>Cuentas sin revisar 24 h después de activarse y todavía sin aviso.</summary>
    Task<IReadOnlyList<Guid>> GetReviewOverdueAsync(DateTime nowUtc, int take, CancellationToken ct);
}
