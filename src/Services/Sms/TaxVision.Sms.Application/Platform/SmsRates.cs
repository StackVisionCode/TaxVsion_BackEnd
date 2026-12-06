using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Sms.Domain.Rates;
using Wolverine;

namespace TaxVision.Sms.Application.Platform;

/// <summary>Tarifas por segmento de la plataforma (sin oficina).</summary>
public interface ISmsRateRepository
{
    Task<IReadOnlyList<SmsRate>> ListAsync(CancellationToken ct);

    Task AddAsync(SmsRate rate, CancellationToken ct);

    void Remove(SmsRate rate);
}

public sealed record SmsRateItem(string DestinationPrefix, decimal PricePerSegmentUsd, DateTime UpdatedAtUtc);

public sealed record SmsRatesResponse(IReadOnlyList<SmsRateItem> Rates);

public sealed record GetSmsRatesQuery;

public sealed record SmsRateInput(string DestinationPrefix, decimal PricePerSegmentUsd);

/// <summary>Reemplaza el conjunto completo de tarifas. Repetir el mismo conjunto no cambia nada ni deja registro.</summary>
public sealed record SetSmsRatesCommand(
    IReadOnlyList<SmsRateInput>? Rates,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

internal static class SmsRateItems
{
    public static SmsRatesResponse Of(IEnumerable<SmsRate> rates) =>
        new(
            rates
                .OrderBy(r => r.DestinationPrefix == SmsRateCard.BasePrefix ? 0 : 1)
                .ThenBy(r => r.DestinationPrefix, StringComparer.Ordinal)
                .Select(r => new SmsRateItem(r.DestinationPrefix, r.PricePerSegmentUsd, r.UpdatedAtUtc))
                .ToList()
        );

    public static object Snapshot(IEnumerable<(string Prefix, decimal Price)> rates) =>
        rates
            .OrderBy(r => r.Prefix, StringComparer.Ordinal)
            .Select(r => new { prefix = r.Prefix, pricePerSegmentUsd = r.Price })
            .ToList();
}

public static class GetSmsRatesHandler
{
    public static async Task<SmsRatesResponse> Handle(
        GetSmsRatesQuery query,
        ISmsRateRepository rates,
        CancellationToken ct
    ) => SmsRateItems.Of(await rates.ListAsync(ct));
}

public static class SetSmsRatesHandler
{
    public static async Task<Result<SmsRatesResponse>> Handle(
        SetSmsRatesCommand command,
        ISmsRateRepository rates,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar tarifas: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SmsRatesResponse>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<SmsRatesResponse>(SmsRateErrors.ActorRequired);
        var input = (command.Rates ?? [])
            .Select(r => (Prefix: r.DestinationPrefix ?? string.Empty, Price: r.PricePerSegmentUsd))
            .ToList();
        var valid = SmsRateCard.Validate(input);
        if (valid.IsFailure)
            return Result.Failure<SmsRatesResponse>(valid.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var current = await rates.ListAsync(ct);
        var wanted = input.ToDictionary(r => r.Prefix.Trim(), r => r.Price, StringComparer.Ordinal);
        var unchanged =
            current.Count == wanted.Count
            && current.All(r =>
                wanted.TryGetValue(r.DestinationPrefix, out var price) && price == r.PricePerSegmentUsd
            );
        if (unchanged)
            return Result.Success(SmsRateItems.Of(current));

        // El registro del operador se arma antes de tocar y guardar, y sale después.
        var audit = SmsOperatorAudit.Build(
            command.Operator,
            SmsOperatorAudit.RatesChanged,
            SmsOperatorAudit.RatesResource,
            SmsOperatorAudit.RatesResourceId,
            before: SmsRateItems.Snapshot(current.Select(r => (r.DestinationPrefix, r.PricePerSegmentUsd))),
            after: SmsRateItems.Snapshot(wanted.Select(w => (w.Key, w.Value))),
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<SmsRatesResponse>(audit.Error);

        var result = new List<SmsRate>();
        foreach (var rate in current)
        {
            if (wanted.TryGetValue(rate.DestinationPrefix, out var price))
            {
                rate.Reprice(price, command.ActorUserId, now);
                result.Add(rate);
            }
            else
                rates.Remove(rate);
        }
        foreach (var (prefix, price) in wanted)
        {
            if (current.Any(r => r.DestinationPrefix == prefix))
                continue;
            var created = SmsRate.Create(prefix, price, command.ActorUserId, now).Value;
            await rates.AddAsync(created, ct);
            result.Add(created);
        }

        await unitOfWork.SaveChangesAsync(ct);
        await SmsOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success(SmsRateItems.Of(result));
    }
}
