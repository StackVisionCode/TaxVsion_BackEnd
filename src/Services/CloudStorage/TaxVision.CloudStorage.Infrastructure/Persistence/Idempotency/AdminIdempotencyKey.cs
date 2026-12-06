using BuildingBlocks.Domain;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Idempotency;

/// <summary>
/// Clave <c>Idempotency-Key</c> de una escritura de plataforma: única por operador y clave, guarda la ruta, el hash
/// del cuerpo y la respuesta. Vive 24 h.
/// </summary>
public sealed class AdminIdempotencyKey
{
    public const int MaxKeyLength = 100;
    public const int MaxRouteLength = 400;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    public Guid Id { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que envió la clave; registro técnico de 24 h.")]
    public Guid OperatorUserId { get; private set; }

    public string Key { get; private set; } = default!;
    public string Route { get; private set; } = default!;
    public string BodyHash { get; private set; } = default!;
    public int? ResponseStatusCode { get; private set; }
    public string? ResponseJson { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public bool IsCompleted => CompletedAtUtc is not null;

    private AdminIdempotencyKey() { }

    public static AdminIdempotencyKey Begin(
        Guid operatorUserId,
        string key,
        string route,
        string bodyHash,
        DateTime nowUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            OperatorUserId = operatorUserId,
            Key = key,
            Route = route,
            BodyHash = bodyHash,
            CreatedAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc.Add(Lifetime),
        };

    public bool Matches(string route, string bodyHash) =>
        string.Equals(Route, route, StringComparison.OrdinalIgnoreCase)
        && string.Equals(BodyHash, bodyHash, StringComparison.OrdinalIgnoreCase);

    public bool IsExpired(DateTime nowUtc) => nowUtc >= ExpiresAtUtc;

    public void Complete(int statusCode, string? responseJson, DateTime nowUtc)
    {
        ResponseStatusCode = statusCode;
        ResponseJson = responseJson;
        CompletedAtUtc = nowUtc;
    }
}
