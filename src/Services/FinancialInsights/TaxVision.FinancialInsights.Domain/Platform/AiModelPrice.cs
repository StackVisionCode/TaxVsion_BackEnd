using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.FinancialInsights.Domain.Platform;

/// <summary>
/// Precio de un modelo de IA por millón de tokens, vigente desde una fecha (una fila por versión). El coste de uso
/// toma la versión vigente al completar cada documento. Lo cambia un operador de plataforma; no es de ninguna oficina.
/// </summary>
public sealed class AiModelPrice : TenantlessAggregateRoot
{
    public const int MaxModelLength = 100;
    public const decimal MaxPerMillion = 10_000m;
    public const string Usd = "USD";

    private AiModelPrice() { }

    public string Model { get; private set; } = string.Empty;
    public decimal InputPerMillion { get; private set; }
    public decimal OutputPerMillion { get; private set; }
    public string Currency { get; private set; } = Usd;
    public DateTime EffectiveFromUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que fijó el precio; null en el valor sembrado.")]
    public Guid? UpdatedByUserId { get; private set; }

    public static Result<AiModelPrice> Create(
        string? model,
        decimal inputPerMillion,
        decimal outputPerMillion,
        string? currency,
        DateTime effectiveFromUtc,
        Guid? actorUserId,
        DateTime nowUtc
    )
    {
        var valid = Validate(model, inputPerMillion, outputPerMillion, currency);
        if (valid.IsFailure)
            return Result.Failure<AiModelPrice>(valid.Error);
        return Result.Success(
            new AiModelPrice
            {
                Model = model!.Trim(),
                InputPerMillion = inputPerMillion,
                OutputPerMillion = outputPerMillion,
                Currency = Usd,
                EffectiveFromUtc = effectiveFromUtc,
                UpdatedAtUtc = nowUtc,
                UpdatedByUserId = actorUserId,
            }
        );
    }

    /// <summary>Modelo de 1 a 100 caracteres, precios de 0 a 10 000 por millón y solo USD (el coste se suma en USD).</summary>
    public static Result Validate(string? model, decimal inputPerMillion, decimal outputPerMillion, string? currency)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Trim().Length > MaxModelLength)
            return Result.Failure(AiModelPriceErrors.InvalidModel);
        if (inputPerMillion is < 0 or > MaxPerMillion || outputPerMillion is < 0 or > MaxPerMillion)
            return Result.Failure(AiModelPriceErrors.InvalidPrice);
        return string.Equals(currency?.Trim() ?? Usd, Usd, StringComparison.OrdinalIgnoreCase)
            ? Result.Success()
            : Result.Failure(AiModelPriceErrors.UnsupportedCurrency);
    }

    public bool HasPrice(decimal inputPerMillion, decimal outputPerMillion) =>
        InputPerMillion == inputPerMillion && OutputPerMillion == outputPerMillion;

    /// <summary>Corrige el precio de esta misma versión (misma fecha de vigencia).</summary>
    public Result Reprice(decimal inputPerMillion, decimal outputPerMillion, Guid actorUserId, DateTime nowUtc)
    {
        var valid = Validate(Model, inputPerMillion, outputPerMillion, Usd);
        if (valid.IsFailure)
            return valid;
        InputPerMillion = inputPerMillion;
        OutputPerMillion = outputPerMillion;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        return Result.Success();
    }

    public decimal CostOf(long inputTokens, long outputTokens) =>
        Math.Round((inputTokens * InputPerMillion + outputTokens * OutputPerMillion) / 1_000_000m, 6);
}

public static class AiModelPriceErrors
{
    public static readonly Error InvalidModel = new(
        "AiModelPrice.InvalidModel",
        $"The model is required and must be {AiModelPrice.MaxModelLength} characters or fewer."
    );

    public static readonly Error InvalidPrice = new(
        "AiModelPrice.InvalidPrice",
        $"Prices per million tokens must be between 0 and {AiModelPrice.MaxPerMillion}."
    );

    public static readonly Error UnsupportedCurrency = new(
        "AiModelPrice.UnsupportedCurrency",
        "Only USD prices are supported."
    );

    public static readonly Error ActorRequired = new("AiModelPrice.ActorRequired", "The operator is required.");
}
