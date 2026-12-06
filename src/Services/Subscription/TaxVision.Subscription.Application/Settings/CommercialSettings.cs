using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Settings;
using Wolverine;

namespace TaxVision.Subscription.Application.Settings;

/// <summary>V2-F6-L17: los topes comerciales vigentes.</summary>
public sealed record GetCommercialSettingsQuery;

/// <summary>Cambia el máximo de días que el operador puede extender un período.</summary>
public sealed record ChangeMaxPeriodExtensionDaysCommand(
    int Days,
    string? Reason,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Cambia el tope del descuento que puede dar ventas.</summary>
public sealed record ChangeSalesDiscountCapCommand(
    int Percent,
    string? Reason,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record CommercialSettingsResponse(
    int MaxPeriodExtensionDays,
    int SalesDiscountCapPercent,
    DateTime UpdatedAtUtc,
    Guid UpdatedBy
)
{
    public static CommercialSettingsResponse From(PlatformCommercialSettings settings) =>
        new(
            settings.MaxPeriodExtensionDays,
            settings.SalesDiscountCapPercent,
            settings.UpdatedAtUtc,
            settings.UpdatedBy
        );
}

public static class GetCommercialSettingsHandler
{
    // Sin fila (base sin migrar), los valores sembrados.
    public static async Task<CommercialSettingsResponse> Handle(
        GetCommercialSettingsQuery query,
        IPlatformCommercialSettingsRepository settings,
        CancellationToken ct
    ) =>
        CommercialSettingsResponse.From(
            await settings.GetAsync(ct) ?? PlatformCommercialSettings.Seed(DateTime.UtcNow)
        );
}

public static class ChangeMaxPeriodExtensionDaysHandler
{
    public static Task<Result<CommercialSettingsResponse>> Handle(
        ChangeMaxPeriodExtensionDaysCommand command,
        IPlatformCommercialSettingsRepository settings,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        CommercialSettingsChange.ApplyAsync(
            "commercial_settings.max_period_extension_changed",
            command.Reason,
            command.OperatorUserId,
            command.Operator,
            (row, nowUtc) => row.ChangeMaxPeriodExtensionDays(command.Days, command.OperatorUserId, nowUtc),
            settings,
            unitOfWork,
            audit,
            correlation,
            bus,
            ct
        );
}

public static class ChangeSalesDiscountCapHandler
{
    public static Task<Result<CommercialSettingsResponse>> Handle(
        ChangeSalesDiscountCapCommand command,
        IPlatformCommercialSettingsRepository settings,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        CommercialSettingsChange.ApplyAsync(
            "commercial_settings.sales_discount_cap_changed",
            command.Reason,
            command.OperatorUserId,
            command.Operator,
            (row, nowUtc) => row.ChangeSalesDiscountCapPercent(command.Percent, command.OperatorUserId, nowUtc),
            settings,
            unitOfWork,
            audit,
            correlation,
            bus,
            ct
        );
}

/// <summary>Motivo, cambio en la fila, auditoría de catálogo y de operador. Igual para los dos topes.</summary>
internal static class CommercialSettingsChange
{
    public static async Task<Result<CommercialSettingsResponse>> ApplyAsync(
        string action,
        string? rawReason,
        Guid operatorUserId,
        PlatformOperatorStamp? stamp,
        Func<PlatformCommercialSettings, DateTime, Result> change,
        IPlatformCommercialSettingsRepository settings,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(rawReason);
        if (reason.IsFailure)
            return Result.Failure<CommercialSettingsResponse>(reason.Error);

        var row = await settings.GetForUpdateAsync(ct);
        if (row is null)
            return Result.Failure<CommercialSettingsResponse>(
                new Error("CommercialSettings.Missing", "The commercial settings row does not exist.")
            );

        var before = CommercialSettingsResponse.From(row);
        var nowUtc = DateTime.UtcNow;
        var changed = change(row, nowUtc);
        if (changed.IsFailure)
            return Result.Failure<CommercialSettingsResponse>(changed.Error);

        var after = CommercialSettingsResponse.From(row);
        var target = new CatalogAuditTarget(nameof(PlatformCommercialSettings), row.Id, null);
        var operatorAudit = SubscriptionOperatorAudit.Build(
            stamp,
            SubscriptionOperatorAudit.CommercialSettingsChanged,
            nameof(PlatformCommercialSettings),
            row.Id.ToString(),
            after: new { after.MaxPeriodExtensionDays, after.SalesDiscountCapPercent },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<CommercialSettingsResponse>(operatorAudit.Error);

        await CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(operatorUserId),
            action,
            target,
            new { before.MaxPeriodExtensionDays, before.SalesDiscountCapPercent },
            new { after.MaxPeriodExtensionDays, after.SalesDiscountCapPercent },
            reason.Value.Value,
            correlation.CorrelationId,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(after);
    }
}
