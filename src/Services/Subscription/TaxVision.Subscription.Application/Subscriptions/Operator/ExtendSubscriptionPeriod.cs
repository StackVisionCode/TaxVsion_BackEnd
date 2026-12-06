using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Settings;
using Wolverine;

namespace TaxVision.Subscription.Application.Subscriptions.Operator;

/// <summary>V2-F6-L17: el operador extiende el período pagado de una oficina con la versión que vio y un motivo.</summary>
public sealed record ExtendSubscriptionPeriodCommand(
    Guid TenantId,
    int Days,
    long ExpectedVersion,
    string? Reason,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record PeriodExtensionResponse(
    DateTime PreviousPeriodEndUtc,
    DateTime CurrentPeriodEndUtc,
    DateTime? NextRenewalAtUtc,
    long Version
);

/// <summary>
/// El máximo de días sale de la fila de topes comerciales (sin fila, el sembrado). La invariante vive en el agregado;
/// el aviso a la oficina sale por el outbox desde su evento de dominio.
/// </summary>
public static class ExtendSubscriptionPeriodHandler
{
    public static async Task<Result<PeriodExtensionResponse>> Handle(
        ExtendSubscriptionPeriodCommand command,
        ISubscriptionRepository subscriptions,
        IPlatformCommercialSettingsRepository commercialSettings,
        IUnitOfWork unitOfWork,
        ISubscriptionAuditLogWriter audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PeriodExtensionResponse>(reason.Error);

        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure<PeriodExtensionResponse>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        var nowUtc = DateTime.UtcNow;
        var settings = await commercialSettings.GetAsync(ct) ?? PlatformCommercialSettings.Seed(nowUtc);
        var previousEndUtc = subscription.CurrentPeriodEndUtc;
        var operatorAudit = SubscriptionOperatorAudit.Build(
            command.Operator,
            SubscriptionOperatorAudit.PeriodExtended,
            SubscriptionOperatorAudit.SubscriptionResource,
            subscription.Id.ToString(),
            targetTenantId: command.TenantId,
            after: new
            {
                days = command.Days,
                previousPeriodEndUtc = previousEndUtc,
                newPeriodEndUtc = previousEndUtc.AddDays(command.Days),
            },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PeriodExtensionResponse>(operatorAudit.Error);

        var extended = subscription.ExtendPeriod(
            command.Days,
            settings.MaxPeriodExtensionDays,
            command.ExpectedVersion,
            command.OperatorUserId,
            nowUtc
        );
        if (extended.IsFailure)
            return Result.Failure<PeriodExtensionResponse>(extended.Error);

        await AuditEntryFactory.AppendAsync(
            audit,
            command.TenantId,
            "TenantSubscription",
            subscription.Id,
            "TenantSubscription.PeriodExtended",
            command.OperatorUserId,
            correlation.CorrelationId,
            before: new { CurrentPeriodEndUtc = previousEndUtc },
            after: new
            {
                subscription.CurrentPeriodEndUtc,
                subscription.NextRenewalAtUtc,
                command.Days,
            },
            reason.Value.Value,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(
            new PeriodExtensionResponse(
                previousEndUtc,
                subscription.CurrentPeriodEndUtc,
                subscription.NextRenewalAtUtc,
                subscription.Version
            )
        );
    }
}
