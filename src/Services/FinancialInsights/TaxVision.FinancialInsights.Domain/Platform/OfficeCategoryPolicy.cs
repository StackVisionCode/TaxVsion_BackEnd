using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.FinancialInsights.Domain.Platform;

/// <summary>
/// Cuántas categorías propias puede tener activas cada oficina. Una sola fila, de plataforma: la cambia un operador.
/// </summary>
public sealed class OfficeCategoryPolicy : TenantlessAggregateRoot
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 200;

    /// <summary>Id fijo de la única fila (sembrada con el valor inicial).</summary>
    public static readonly Guid SingletonId = new("7d1f6c1e-3b0a-4f5e-9c55-0f2a6f1b9a01");

    private OfficeCategoryPolicy() { }

    public int Limit { get; private set; } = DefaultLimit;
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que cambió el tope; null en el valor sembrado.")]
    public Guid? UpdatedByUserId { get; private set; }

    public static OfficeCategoryPolicy Initial(DateTime nowUtc) =>
        new()
        {
            Id = SingletonId,
            Limit = DefaultLimit,
            UpdatedAtUtc = nowUtc,
        };

    public static Result Validate(int limit) =>
        limit is < 0 or > MaxLimit ? Result.Failure(OfficeCategoryPolicyErrors.InvalidLimit) : Result.Success();

    /// <summary><c>false</c> si el tope ya era ese.</summary>
    public Result<bool> ChangeLimit(int limit, Guid actorUserId, DateTime nowUtc)
    {
        var valid = Validate(limit);
        if (valid.IsFailure)
            return Result.Failure<bool>(valid.Error);
        if (limit == Limit)
            return Result.Success(false);
        Limit = limit;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        return Result.Success(true);
    }
}

public static class OfficeCategoryPolicyErrors
{
    public static readonly Error InvalidLimit = new(
        "OfficeCategoryPolicy.InvalidLimit",
        "The limit must be between 0 and 200."
    );
    public static readonly Error ActorRequired = new("OfficeCategoryPolicy.ActorRequired", "The operator is required.");
}
