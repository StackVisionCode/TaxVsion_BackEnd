using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Domain.Rates;

namespace TaxVision.Sms.Tests.Fakes;

/// <summary>Tarifas en memoria. Vacía por defecto: el mensaje nace sin coste estimado.</summary>
internal sealed class FakeSmsRateRepository : ISmsRateRepository
{
    public List<SmsRate> Rates { get; } = [];

    public Task<IReadOnlyList<SmsRate>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SmsRate>>([.. Rates]);

    public Task AddAsync(SmsRate rate, CancellationToken ct)
    {
        Rates.Add(rate);
        return Task.CompletedTask;
    }

    public void Remove(SmsRate rate) => Rates.Remove(rate);
}
