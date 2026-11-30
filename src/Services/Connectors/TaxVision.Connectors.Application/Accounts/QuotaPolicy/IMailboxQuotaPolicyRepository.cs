using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>La única fila de la política del tope de buzones y su historial.</summary>
public interface IMailboxQuotaPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rige <c>Measure</c>).</summary>
    Task<MailboxQuotaPolicy?> GetAsync(CancellationToken ct);

    /// <summary>Solo el modo vigente, sin seguimiento (lectura de la caché).</summary>
    Task<MailboxCapacityMode?> GetModeAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<MailboxQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(MailboxQuotaPolicy policy, CancellationToken ct);
}
