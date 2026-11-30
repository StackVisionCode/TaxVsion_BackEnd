using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Modo vigente del interruptor del acceso por aplicación, con caché corta. Sin fila, <c>Enforce</c>.</summary>
public interface IApplicationAccessModeReader
{
    Task<ApplicationAccessMode> GetAsync(CancellationToken ct = default);

    /// <summary>Descarta el modo en caché para que la siguiente lectura tome el recién guardado.</summary>
    void Invalidate();
}
