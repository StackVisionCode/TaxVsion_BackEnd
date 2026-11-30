using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access;

/// <summary>Modo vigente de la política de acceso a la app (con caché corta). Sin fila, <c>Enforce</c>.</summary>
public interface IMobileAppAccessModeReader
{
    Task<MobileAppAccessMode> GetAsync(CancellationToken ct);

    void Invalidate();
}
