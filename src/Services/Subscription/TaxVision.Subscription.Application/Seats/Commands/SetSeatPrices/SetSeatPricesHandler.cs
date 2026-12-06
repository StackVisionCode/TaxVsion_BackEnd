using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Subscription.Application.Seats.Commands.SetSeatPrices;

public static class SetSeatPricesHandler
{
    // PRC-01: edición nueva del tipo, idempotente ante el mismo precio y auditada con motivo. Guarda y después avisa al
    // catálogo (PRICE-GAP-06), como los precios de plan y add-on.
    public static async Task<Result> Handle(
        SetSeatPricesCommand command,
        ISeatPricingRepository seatPricing,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var request = Parse(command);
        if (request.IsFailure)
            return request;

        var pricing = await seatPricing.GetForUpdateAsync(ct);
        if (pricing is null)
            return Result.Failure(new Error("SeatPricing.NotFound", "Seat pricing catalog does not exist."));

        var (seatType, monthly, yearly) = request.Value;
        var before = CatalogAuditViews.Of(pricing);
        var revised = pricing.ReviseTypePrices(
            seatType,
            monthly,
            yearly,
            command.Reason,
            command.ActorUserId,
            DateTime.UtcNow
        );
        if (revised.IsFailure || !revised.Value)
            return revised;

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "seat.prices",
            Target(command, pricing),
            command.Reason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await RecordAsync(audit, command, pricing, before, correlation.CorrelationId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "seat.prices",
                EntityId = pricing.Id,
                EntityCode = seatType.ToString(),
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    private static Result<(SeatType SeatType, Money Monthly, Money Yearly)> Parse(SetSeatPricesCommand command)
    {
        var reason = PriceChangeReason.Validate(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<(SeatType, Money, Money)>(reason.Error);

        if (!Enum.TryParse<SeatType>(command.SeatType, ignoreCase: true, out var seatType))
            return Result.Failure<(SeatType, Money, Money)>(new Error("Seat.InvalidType", "Unknown seat type."));

        var monthly = Money.Create(command.MonthlyUsd, "USD");
        if (monthly.IsFailure)
            return Result.Failure<(SeatType, Money, Money)>(monthly.Error);

        var yearly = Money.Create(command.YearlyUsd, "USD");
        return yearly.IsFailure
            ? Result.Failure<(SeatType, Money, Money)>(yearly.Error)
            : Result.Success((seatType, monthly.Value, yearly.Value));
    }

    private static CatalogAuditTarget Target(SetSeatPricesCommand command, SeatPricing pricing) =>
        new("SeatPricing", pricing.Id, command.SeatType);

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        SetSeatPricesCommand command,
        SeatPricing pricing,
        object before,
        string correlationId,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "seat.prices",
            Target(command, pricing),
            before,
            CatalogAuditViews.Of(pricing),
            command.Reason,
            correlationId,
            DateTime.UtcNow,
            ct
        );
}
