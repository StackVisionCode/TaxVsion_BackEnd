using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>Tope de buzones de prueba: libro en memoria, límite fijo (null = ilimitado) y modo (Off por defecto).</summary>
internal static class TestMailboxCapacity
{
    public static MailboxCapacity Create(
        FakeMailboxQuotaLedger? ledger = null,
        long? limit = null,
        MailboxCapacityMode mode = MailboxCapacityMode.Off,
        FixedMailboxQuotaMode? modes = null
    )
    {
        var store = ledger ?? new FakeMailboxQuotaLedger();
        return new MailboxCapacity(
            store,
            store,
            new FakeMailboxLimitReader(limit),
            Options.Create(new MailboxCapacityOptions()),
            modes ?? new FixedMailboxQuotaMode(mode),
            new FakeCorrelationContext(),
            TimeProvider.System,
            NullLogger<MailboxCapacity>.Instance
        );
    }
}

/// <summary>Modo del tope que en producción sale de la política en la base.</summary>
internal sealed class FixedMailboxQuotaMode(MailboxCapacityMode value = MailboxCapacityMode.Measure)
    : IMailboxQuotaModeReader
{
    public MailboxCapacityMode Value { get; set; } = value;

    public Task<MailboxCapacityMode> GetAsync(CancellationToken ct) => Task.FromResult(Value);

    public void Invalidate() { }
}

internal sealed class FakeMailboxLimitReader(long? limit) : IMailboxLimitReader
{
    public long? Limit { get; set; } = limit;

    public Task<long?> GetLimitAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(Limit);
}
