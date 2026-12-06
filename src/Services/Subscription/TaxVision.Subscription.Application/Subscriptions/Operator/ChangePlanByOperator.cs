using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Subscription.Application.Subscriptions.Operator;

/// <summary>V2-F6-L05: el operador cambia el plan, la edición o el ciclo de una oficina con el token de la vista previa.</summary>
public sealed record ChangePlanByOperatorCommand(
    Guid TenantId,
    string PlanCode,
    string? BillingCycle,
    string? PreviewToken,
    string? Reason,
    Guid OperatorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class PlanChangePreviewErrors
{
    public static readonly Error Required = new(
        "Subscription.PlanChangePreviewRequired",
        "Preview the plan change first and send its preview token."
    );

    public static readonly Error Expired = new(
        "Subscription.PlanChangePreviewExpired",
        "The preview expired. Preview the plan change again and confirm."
    );

    public static readonly Error Stale = new(
        "Subscription.PlanChangePreviewStale",
        "Something changed since the preview. Preview it again and confirm."
    );
}

/// <summary>
/// Valida motivo y token (vigente y del mismo estado) y entrega el cambio al MISMO comando que usa la oficina
/// (<see cref="ChangePlanCommand"/>): mismo prorrateo, mismo cobro off-session, mismos eventos y correo. Sin
/// transacción: el comando de la oficina guarda y publica en la suya.
/// </summary>
public static class ChangePlanByOperatorHandler
{
    [NonTransactional]
    public static async Task<Result<ChangePlanResult>> Handle(
        ChangePlanByOperatorCommand command,
        OperatorPlanChangePreviewer previewer,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<ChangePlanResult>(reason.Error);
        if (string.IsNullOrWhiteSpace(command.PreviewToken))
            return Result.Failure<ChangePlanResult>(PlanChangePreviewErrors.Required);
        if (!PlanChangePreviewToken.TryReadExpiry(command.PreviewToken, out var expiresAtUtc))
            return Result.Failure<ChangePlanResult>(PlanChangePreviewErrors.Stale);

        var nowUtc = DateTime.UtcNow;
        if (PlanChangePreviewToken.IsExpired(expiresAtUtc, nowUtc))
            return Result.Failure<ChangePlanResult>(PlanChangePreviewErrors.Expired);

        var preview = await previewer.PreviewAsync(
            command.TenantId,
            command.PlanCode,
            command.BillingCycle,
            nowUtc,
            ct,
            expiresAtUtc
        );
        if (preview.IsFailure)
            return Result.Failure<ChangePlanResult>(preview.Error);
        if (!CatalogConfirmation.Matches(preview.Value.PreviewToken, command.PreviewToken))
            return Result.Failure<ChangePlanResult>(PlanChangePreviewErrors.Stale);
        if (preview.Value.Change.Blocked)
            return Result.Failure<ChangePlanResult>(
                new Error(
                    preview.Value.Change.BlockedReason ?? "Subscription.PlanChangeBlocked",
                    preview.Value.Change.BlockedMessage ?? "The office does not fit in the target plan."
                )
            );

        return await bus.InvokeAsync<Result<ChangePlanResult>>(
            new ChangePlanCommand(
                command.TenantId,
                command.PlanCode,
                command.BillingCycle,
                command.OperatorUserId,
                OperatorReason: reason.Value.Value,
                Operator: command.Operator
            ),
            ct
        );
    }
}
