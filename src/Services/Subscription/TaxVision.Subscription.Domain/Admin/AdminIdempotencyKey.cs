using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Admin;

/// <summary>
/// Idempotency-Key de una escritura de dinero del panel: única por operador, ruta y clave; guarda el hash del cuerpo y
/// la respuesta para devolverla si el mismo intento llega repetido. Vive 24 h; vencida se reemplaza.
/// </summary>
public sealed class AdminIdempotencyKey : BaseEntity
{
    public const int KeyMaxLength = 200;
    public const int RouteMaxLength = 400;
    public const int BodyHashLength = 64;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    [UserReference(UserReferenceKind.Provenance, Note = "Operador de plataforma que envió la clave.")]
    public Guid OperatorUserId { get; private set; }
    public string Route { get; private set; } = default!;
    public string Key { get; private set; } = default!;
    public string BodyHash { get; private set; } = default!;
    public int? ResponseStatusCode { get; private set; }
    public string? ResponseBody { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public bool IsCompleted => ResponseStatusCode is not null;

    private AdminIdempotencyKey() { }

    public static Result<AdminIdempotencyKey> Reserve(
        Guid operatorUserId,
        string route,
        string key,
        string bodyHash,
        DateTime nowUtc
    )
    {
        if (operatorUserId == Guid.Empty)
            return Result.Failure<AdminIdempotencyKey>(AdminIdempotencyErrors.MissingOperator);
        if (string.IsNullOrWhiteSpace(key) || key.Length > KeyMaxLength)
            return Result.Failure<AdminIdempotencyKey>(AdminIdempotencyErrors.InvalidKey);
        if (string.IsNullOrWhiteSpace(route) || route.Length > RouteMaxLength || bodyHash.Length != BodyHashLength)
            return Result.Failure<AdminIdempotencyKey>(AdminIdempotencyErrors.InvalidRequest);

        var entry = new AdminIdempotencyKey
        {
            OperatorUserId = operatorUserId,
            Route = route,
            Key = key,
        };
        entry.Start(bodyHash, nowUtc);
        return Result.Success(entry);
    }

    public bool IsExpired(DateTime nowUtc) => nowUtc >= ExpiresAtUtc;

    public bool Matches(string bodyHash) => string.Equals(BodyHash, bodyHash, StringComparison.Ordinal);

    /// <summary>Clave vencida: el mismo registro se reutiliza para el intento nuevo.</summary>
    public void Restart(string bodyHash, DateTime nowUtc) => Start(bodyHash, nowUtc);

    public void Complete(int statusCode, string? responseBody, DateTime nowUtc)
    {
        ResponseStatusCode = statusCode;
        ResponseBody = responseBody;
        CompletedAtUtc = nowUtc;
    }

    private void Start(string bodyHash, DateTime nowUtc)
    {
        BodyHash = bodyHash;
        ResponseStatusCode = null;
        ResponseBody = null;
        CompletedAtUtc = null;
        CreatedAtUtc = nowUtc;
        ExpiresAtUtc = nowUtc + Lifetime;
    }
}

public static class AdminIdempotencyErrors
{
    public static readonly Error Conflict = new(
        "Idempotency.Conflict",
        "This Idempotency-Key was already used with a different request."
    );

    public static readonly Error InProgress = new(
        "Idempotency.InProgress",
        "A request with this Idempotency-Key is still in progress. Try again shortly."
    );

    public static readonly Error InvalidKey = new(
        "Idempotency.InvalidKey",
        $"Idempotency-Key must have between 1 and {AdminIdempotencyKey.KeyMaxLength} characters."
    );

    public static readonly Error InvalidRequest = new("Idempotency.InvalidRequest", "The request cannot be keyed.");

    public static readonly Error MissingOperator = new(
        "Idempotency.MissingOperator",
        "Idempotency-Key requires an authenticated operator."
    );
}
