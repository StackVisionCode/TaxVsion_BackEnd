using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Growth.Tests.Application.Fakes;

/// <summary>Tope de descuento en memoria; sin fila, el handler usa los valores de inicio.</summary>
internal sealed class InMemoryCodeDiscountCapSettingsRepository(CodeDiscountCapSettings? settings = null)
    : ICodeDiscountCapSettingsRepository
{
    internal CodeDiscountCapSettings? Settings { get; private set; } = settings;

    public Task<CodeDiscountCapSettings?> GetAsync(CancellationToken ct = default) => Task.FromResult(Settings);

    public Task<CodeDiscountCapSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        Task.FromResult(Settings);

    public Task AddAsync(CodeDiscountCapSettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        return Task.CompletedTask;
    }
}
