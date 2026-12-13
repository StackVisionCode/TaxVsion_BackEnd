using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.WalletIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Pricing;
using Wolverine;

namespace TaxVision.Wallet.Application.Pricing;

/// <summary>
/// Publica una versión nueva del catálogo (PlatformAdmin). Inmutable: no edita la vigente, crea otra con
/// número mayor. Una suba rige con 30 días de aviso (PW-15); una baja, ya. Las ejecuciones ya autorizadas
/// conservan su versión.
/// </summary>
public sealed record PublishPricesCommand(
    Guid UserId,
    PerChannelUnitPrices Prices,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Precios por canal a publicar (micros). Null = no se fija ese canal.</summary>
public sealed record PerChannelUnitPrices(long? Email, long? Sms, long? Push, long? WhatsApp)
{
    public IReadOnlyDictionary<PriceChannel, long> ToMap()
    {
        var map = new Dictionary<PriceChannel, long>();
        if (Email is not null)
            map[PriceChannel.Email] = Email.Value;
        if (Sms is not null)
            map[PriceChannel.Sms] = Sms.Value;
        if (Push is not null)
            map[PriceChannel.Push] = Push.Value;
        if (WhatsApp is not null)
            map[PriceChannel.WhatsApp] = WhatsApp.Value;
        return map;
    }
}

public static class PublishPricesHandler
{
    public static async Task<Result<RatesView>> Handle(
        PublishPricesCommand command,
        IPriceBookRepository priceBook,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var nextVersion = await priceBook.GetMaxVersionAsync(ct) + 1;
        var active = await priceBook.GetActiveVersionAsync(ct);
        var latest = (await priceBook.ListVersionsAsync(1, ct)).FirstOrDefault();
        var effectiveFrom = PriceBookVersion.EffectiveFromFor(command.Prices.ToMap(), active, DateTime.UtcNow);
        var created = PriceBookVersion.Publish(nextVersion, command.Prices.ToMap(), command.UserId, effectiveFrom);
        if (created.IsFailure)
            return Result.Failure<RatesView>(created.Error);

        var map = command.Prices.ToMap();
        var operatorAudit = WalletOperatorAudit.Build(
            command.Operator,
            WalletOperatorAudit.PricesPublished,
            WalletOperatorAudit.PriceBookResource,
            created.Value.Version.ToString(),
            after: new
            {
                version = created.Value.Version,
                channels = map.Keys.Select(c => c.ToString()).ToArray(),
                effectiveFromUtc = created.Value.EffectiveFromUtc,
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<RatesView>(operatorAudit.Error);

        await priceBook.AddVersionAsync(created.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await WalletOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        await TellOfficesAsync(command, created.Value, active, latest, priceBook, bus, ct);

        var rates = created
            .Value.Rules.Select(r => new RateView(r.Channel.ToString(), r.UnitPriceMicros))
            .OrderBy(r => r.Channel)
            .ToList();
        return Result.Success(new RatesView(created.Value.Version, created.Value.EffectiveFromUtc, rates));
    }

    /// <summary>PW-15: una suba se avisa a cada oficina con monedero; Notification manda el correo y la campana.</summary>
    private static async Task TellOfficesAsync(
        PublishPricesCommand command,
        PriceBookVersion published,
        PriceBookVersion? active,
        PriceBookVersion? latest,
        IPriceBookRepository priceBook,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var prices = command.Prices.ToMap();
        var increases = PriceBookVersion
            .RaisedChannels(prices, active)
            .Select(channel => new WalletPriceIncrease(
                channel.ToString(),
                active?.UnitPriceMicros(channel) ?? 0,
                prices[channel]
            ))
            .ToList();
        if (increases.Count == 0)
        {
            await TellCancelledAsync(command, published, active, latest, priceBook, bus, ct);
            return;
        }

        foreach (var tenantId in await priceBook.ListOfficesWithWalletAsync(ct))
            await bus.PublishAsync(
                new WalletPriceIncreaseScheduledIntegrationEvent
                {
                    TenantId = tenantId,
                    CorrelationId = command.Operator?.CorrelationId ?? published.Id.ToString("N"),
                    PriceBookVersion = published.Version,
                    EffectiveFromUtc = published.EffectiveFromUtc,
                    Increases = increases,
                }
            );
    }

    /// <summary>La suba agendada ya no se aplicará: se avisa a las mismas oficinas.</summary>
    private static async Task TellCancelledAsync(
        PublishPricesCommand command,
        PriceBookVersion published,
        PriceBookVersion? active,
        PriceBookVersion? latest,
        IPriceBookRepository priceBook,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (latest is null || latest.EffectiveFromUtc <= published.EffectiveFromUtc)
            return;

        var scheduled = latest.Rules.ToDictionary(rule => rule.Channel, rule => rule.UnitPriceMicros);
        var prices = PriceBookVersion
            .RaisedChannels(scheduled, active)
            .Select(channel => new WalletMessagePrice(channel.ToString(), published.UnitPriceMicros(channel) ?? 0))
            .ToList();
        if (prices.Count == 0)
            return;

        foreach (var tenantId in await priceBook.ListOfficesWithWalletAsync(ct))
            await bus.PublishAsync(
                new WalletPriceIncreaseCancelledIntegrationEvent
                {
                    TenantId = tenantId,
                    CorrelationId = command.Operator?.CorrelationId ?? published.Id.ToString("N"),
                    PriceBookVersion = published.Version,
                    PlannedForUtc = latest.EffectiveFromUtc,
                    Prices = prices,
                }
            );
    }
}
