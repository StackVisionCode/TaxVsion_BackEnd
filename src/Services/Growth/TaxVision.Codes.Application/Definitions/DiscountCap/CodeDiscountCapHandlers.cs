using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Codes.Application.Abstractions;
using TaxVision.Codes.Application.Platform;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Codes.Application.Definitions.DiscountCap;

/// <summary>Tope de descuento vigente; sin cambios del operador, los valores de inicio (50 % y 100 USD).</summary>
public sealed record CodeDiscountCapResponse(
    int MaxPercentageBasisPoints,
    long MaxFixedAmountCents,
    string Currency,
    Guid? UpdatedByUserId,
    DateTime? UpdatedAtUtc
)
{
    public static CodeDiscountCapResponse From(CodeDiscountCapSettings settings) =>
        new(
            settings.MaxPercentageBasisPoints,
            settings.MaxFixedAmountCents,
            "USD",
            settings.UpdatedByUserId == Guid.Empty ? null : settings.UpdatedByUserId,
            settings.UpdatedByUserId == Guid.Empty ? null : settings.UpdatedAtUtc
        );
}

public sealed record GetCodeDiscountCapQuery;

public static class GetCodeDiscountCapHandler
{
    public static async Task<Result<CodeDiscountCapResponse>> Handle(
        GetCodeDiscountCapQuery query,
        ICodeDiscountCapSettingsRepository repository,
        CancellationToken ct
    ) =>
        Result.Success(
            CodeDiscountCapResponse.From(await repository.GetAsync(ct) ?? CodeDiscountCapSettings.Defaults())
        );
}

/// <summary>Finanzas cambia el tope; queda en la auditoría de plataforma con el antes y el después.</summary>
public sealed record UpdateCodeDiscountCapCommand(
    Guid ActorUserId,
    int MaxPercentageBasisPoints,
    long MaxFixedAmountCents,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class UpdateCodeDiscountCapHandler
{
    public const string ResourceType = "CodeDiscountCap";

    public static async Task<(
        Result<CodeDiscountCapResponse> Result,
        PlatformOperatorActionRecordedIntegrationEvent? OperatorAudit
    )> Handle(
        UpdateCodeDiscountCapCommand command,
        ICodeDiscountCapSettingsRepository repository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        CancellationToken ct
    )
    {
        // El motivo es obligatorio siempre: el tope solo se cambia desde la consola.
        var reason = CodesOperatorAudit.RequireReason(command.Operator, command.Reason ?? string.Empty);
        if (reason.IsFailure)
            return (Result.Failure<CodeDiscountCapResponse>(reason.Error), null);

        var settings = await repository.GetForUpdateAsync(ct);
        var isNew = settings is null;
        settings ??= CodeDiscountCapSettings.Defaults();
        var before = new { settings.MaxPercentageBasisPoints, settings.MaxFixedAmountCents };

        var updated = settings.Update(
            command.MaxPercentageBasisPoints,
            command.MaxFixedAmountCents,
            command.ActorUserId,
            timeProvider.GetUtcNow().UtcDateTime
        );
        if (updated.IsFailure)
            return (Result.Failure<CodeDiscountCapResponse>(updated.Error), null);

        var audit = CodesOperatorAudit.Build(
            command.Operator,
            CodesOperatorAudit.DiscountCapUpdated,
            ResourceType,
            CodeDiscountCapSettings.SingletonId.ToString(),
            after: new
            {
                Before = before,
                settings.MaxPercentageBasisPoints,
                settings.MaxFixedAmountCents,
            },
            reason: command.Reason
        );
        if (audit.IsFailure)
            return (Result.Failure<CodeDiscountCapResponse>(audit.Error), null);

        if (isNew)
            await repository.AddAsync(settings, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return (Result.Success(CodeDiscountCapResponse.From(settings)), audit.Value);
    }
}
