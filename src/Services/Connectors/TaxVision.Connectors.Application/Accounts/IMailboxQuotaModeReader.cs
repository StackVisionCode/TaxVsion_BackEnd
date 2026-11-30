using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Puerto de lectura del modo vigente del tope, con caché local corta. Sin fila, <c>Measure</c>. Un cambio la
/// invalida en esta instancia; las demás la toman al vencer la caché.
/// </summary>
public interface IMailboxQuotaModeReader
{
    Task<MailboxCapacityMode> GetAsync(CancellationToken ct);

    void Invalidate();
}
