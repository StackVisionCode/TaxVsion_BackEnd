using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Codes.Application.Abstractions;

/// <summary>Fila única con el tope de descuento de los códigos (D-38).</summary>
public interface ICodeDiscountCapSettingsRepository
{
    Task<CodeDiscountCapSettings?> GetAsync(CancellationToken ct = default);

    Task<CodeDiscountCapSettings?> GetForUpdateAsync(CancellationToken ct = default);

    Task AddAsync(CodeDiscountCapSettings settings, CancellationToken ct = default);
}
