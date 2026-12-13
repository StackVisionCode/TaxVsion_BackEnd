using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Referrals.Application.Rewards.ReversalSettings;

/// <summary>Reglas de reversa vigentes; sin cambios del operador, los valores de inicio (60 días y 3 intentos).</summary>
public sealed record ReferralReversalSettingsResponse(
    int ReversalWindowDays,
    int MaxReversalAttempts,
    Guid? UpdatedByUserId,
    DateTime? UpdatedAtUtc
)
{
    public static ReferralReversalSettingsResponse From(ReferralReversalSettings settings) =>
        new(
            settings.ReversalWindowDays,
            settings.MaxReversalAttempts,
            settings.UpdatedByUserId == Guid.Empty ? null : settings.UpdatedByUserId,
            settings.UpdatedByUserId == Guid.Empty ? null : settings.UpdatedAtUtc
        );
}

public sealed record GetReferralReversalSettingsQuery;

public static class GetReferralReversalSettingsHandler
{
    public static async Task<Result<ReferralReversalSettingsResponse>> Handle(
        GetReferralReversalSettingsQuery query,
        IReferralReversalSettingsRepository repository,
        CancellationToken ct
    ) => Result.Success(ReferralReversalSettingsResponse.From(await repository.CurrentAsync(ct)));
}

/// <summary>El operador cambia la ventana o el tope de intentos; queda en la auditoría de plataforma con su motivo.</summary>
public sealed record UpdateReferralReversalSettingsCommand(
    Guid ActorUserId,
    int ReversalWindowDays,
    int MaxReversalAttempts,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class UpdateReferralReversalSettingsHandler
{
    public static async Task<(
        Result<ReferralReversalSettingsResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        UpdateReferralReversalSettingsCommand command,
        IReferralReversalSettingsRepository repository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        // El motivo es obligatorio siempre: las reglas solo se cambian desde la consola.
        var reason = ReferralsOperatorAudit.RequireReason(command.Operator, command.Reason ?? string.Empty);
        if (reason.IsFailure)
            return (Result.Failure<ReferralReversalSettingsResponse>(reason.Error), null);

        var settings = await repository.GetForUpdateAsync(ct);
        var isNew = settings is null;
        settings ??= ReferralReversalSettings.Defaults();
        var before = new { settings.ReversalWindowDays, settings.MaxReversalAttempts };

        var updated = settings.Update(
            command.ReversalWindowDays,
            command.MaxReversalAttempts,
            command.ActorUserId,
            timeProvider.GetUtcNow().UtcDateTime
        );
        if (updated.IsFailure)
            return (Result.Failure<ReferralReversalSettingsResponse>(updated.Error), null);

        var audit = ReferralsOperatorAudit.Build(
            command.Operator,
            ReferralsOperatorAudit.ReversalSettingsUpdated,
            ReferralsOperatorAudit.ReversalSettingsResource,
            ReferralReversalSettings.SingletonId.ToString(),
            after: new
            {
                Before = before,
                settings.ReversalWindowDays,
                settings.MaxReversalAttempts,
            },
            reason: command.Reason
        );
        if (audit.IsFailure)
            return (Result.Failure<ReferralReversalSettingsResponse>(audit.Error), null);

        if (isNew)
            await repository.AddAsync(settings, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return (Result.Success(ReferralReversalSettingsResponse.From(settings)), audit.Value);
    }
}
