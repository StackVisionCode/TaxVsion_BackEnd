using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Domain.Platform;
using Wolverine;

namespace TaxVision.FinancialInsights.Application.Platform;

/// <summary>Versiones de precio de los modelos de IA (sin oficina).</summary>
public interface IAiModelPriceRepository
{
    Task<IReadOnlyList<AiModelPrice>> ListAsync(CancellationToken ct);

    Task<IReadOnlyList<AiModelPrice>> ListForModelAsync(string model, CancellationToken ct);

    Task AddAsync(AiModelPrice price, CancellationToken ct);
}

/// <summary>Una versión de precio. <see cref="IsCurrent"/>: la que rige ahora para su modelo.</summary>
public sealed record AiModelPriceItem(
    string Model,
    decimal InputPerMillion,
    decimal OutputPerMillion,
    string Currency,
    DateTime EffectiveFromUtc,
    DateTime UpdatedAtUtc,
    bool IsCurrent
);

public sealed record AiModelPricesResponse(IReadOnlyList<AiModelPriceItem> Prices);

public sealed record ListAiModelPricesQuery;

/// <summary>
/// El operador fija el precio de un modelo. Sin <paramref name="EffectiveFromUtc"/> rige desde ahora; con la fecha de
/// una versión existente, la corrige.
/// </summary>
public sealed record SetAiModelPriceCommand(
    string Model,
    decimal InputPerMillion,
    decimal OutputPerMillion,
    string? Currency,
    DateTime? EffectiveFromUtc,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class AiModelPriceVersions
{
    /// <summary>La versión que rige en <paramref name="atUtc"/>; antes de la primera, la primera.</summary>
    public static AiModelPrice? InForceAt(IEnumerable<AiModelPrice> versions, DateTime atUtc)
    {
        var ordered = versions.OrderBy(v => v.EffectiveFromUtc).ToList();
        return ordered.LastOrDefault(v => v.EffectiveFromUtc <= atUtc) ?? ordered.FirstOrDefault();
    }

    public static AiModelPriceItem ToItem(AiModelPrice price, bool isCurrent) =>
        new(
            price.Model,
            price.InputPerMillion,
            price.OutputPerMillion,
            price.Currency,
            price.EffectiveFromUtc,
            price.UpdatedAtUtc,
            isCurrent
        );
}

public static class ListAiModelPricesHandler
{
    public static async Task<AiModelPricesResponse> Handle(
        ListAiModelPricesQuery _,
        IAiModelPriceRepository prices,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var items = (await prices.ListAsync(ct))
            .GroupBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .SelectMany(model =>
            {
                var current = AiModelPriceVersions.InForceAt(model, now);
                return model.Select(p => AiModelPriceVersions.ToItem(p, ReferenceEquals(p, current)));
            })
            .OrderBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(p => p.EffectiveFromUtc)
            .ToList();
        return new AiModelPricesResponse(items);
    }
}

public static class SetAiModelPriceHandler
{
    public static async Task<Result<AiModelPriceItem>> Handle(
        SetAiModelPriceCommand command,
        IAiModelPriceRepository prices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar precios: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<AiModelPriceItem>(reason.Error);
        if (command.ActorUserId == Guid.Empty)
            return Result.Failure<AiModelPriceItem>(AiModelPriceErrors.ActorRequired);
        var valid = AiModelPrice.Validate(
            command.Model,
            command.InputPerMillion,
            command.OutputPerMillion,
            command.Currency
        );
        if (valid.IsFailure)
            return Result.Failure<AiModelPriceItem>(valid.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var model = command.Model.Trim();
        var versions = await prices.ListForModelAsync(model, ct);
        var current = AiModelPriceVersions.InForceAt(versions, now);

        // Repetir el precio vigente no crea otra versión: el PUT es idempotente y no deja registro.
        if (
            command.EffectiveFromUtc is null
            && current is not null
            && current.HasPrice(command.InputPerMillion, command.OutputPerMillion)
        )
            return Result.Success(AiModelPriceVersions.ToItem(current, isCurrent: true));

        var effectiveFrom = command.EffectiveFromUtc ?? now;
        var existing = versions.FirstOrDefault(v => v.EffectiveFromUtc == effectiveFrom);
        if (existing is not null && existing.HasPrice(command.InputPerMillion, command.OutputPerMillion))
            return Result.Success(AiModelPriceVersions.ToItem(existing, ReferenceEquals(existing, current)));

        var before = current is null ? null : Snapshot(current);
        AiModelPrice saved;
        if (existing is not null)
        {
            var repriced = existing.Reprice(
                command.InputPerMillion,
                command.OutputPerMillion,
                command.ActorUserId,
                now
            );
            if (repriced.IsFailure)
                return Result.Failure<AiModelPriceItem>(repriced.Error);
            saved = existing;
        }
        else
        {
            var created = AiModelPrice.Create(
                model,
                command.InputPerMillion,
                command.OutputPerMillion,
                command.Currency,
                effectiveFrom,
                command.ActorUserId,
                now
            );
            if (created.IsFailure)
                return Result.Failure<AiModelPriceItem>(created.Error);
            saved = created.Value;
        }

        // El registro del operador se arma antes de guardar y sale después.
        var audit = FinancialInsightsOperatorAudit.Build(
            command.Operator,
            FinancialInsightsOperatorAudit.AiModelPriceChanged,
            FinancialInsightsOperatorAudit.AiModelPriceResource,
            model,
            before: before,
            after: Snapshot(saved),
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure<AiModelPriceItem>(audit.Error);

        if (existing is null)
            await prices.AddAsync(saved, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await FinancialInsightsOperatorAudit.PublishAsync(bus, audit.Value);

        var inForce = AiModelPriceVersions.InForceAt(existing is null ? [.. versions, saved] : versions, now);
        return Result.Success(AiModelPriceVersions.ToItem(saved, ReferenceEquals(saved, inForce)));
    }

    private static object Snapshot(AiModelPrice price) =>
        new
        {
            inputPerMillion = price.InputPerMillion,
            outputPerMillion = price.OutputPerMillion,
            currency = price.Currency,
            effectiveFromUtc = price.EffectiveFromUtc,
        };
}
