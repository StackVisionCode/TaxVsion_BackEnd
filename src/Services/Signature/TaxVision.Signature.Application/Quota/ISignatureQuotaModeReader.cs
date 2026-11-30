using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota;

/// <summary>
/// Puerto de lectura del modo vigente de la cuota, con caché local corta. Sin fila, <c>Measure</c>. Un cambio la
/// invalida en esta instancia; las demás la toman al vencer la caché.
/// </summary>
public interface ISignatureQuotaModeReader
{
    Task<SignatureQuotaMode> GetAsync(CancellationToken ct);

    void Invalidate();
}
