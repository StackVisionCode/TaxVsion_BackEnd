using System.Text.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Results;

namespace BuildingBlocks.Platform.OperatorAudit;

/// <summary>
/// Serializa la foto antes/después de una acción de operador y la rechaza si trae datos sensibles
/// (identificadores fiscales, secretos, cuentas) o textos largos. La auditoría nunca guarda contenido de oficinas.
/// </summary>
public static class AuditSnapshotGuard
{
    public const int MaxTextLength = 2000;

    public static readonly Error Rejected = new(
        "Platform.AuditSnapshotRejected",
        "The audit snapshot contains sensitive keys or text that is too long."
    );

    // Códigos cortos: solo si la clave es exactamente el código ("reinstated" contiene "ein").
    private static readonly HashSet<string> ExactKeys = new(StringComparer.Ordinal) { "ssn", "itin", "ein", "efin" };

    // Palabras largas: basta con que la clave las contenga ("accessToken", "newPassword").
    private static readonly string[] ContainedKeys =
    [
        "taxidentifier",
        "password",
        "token",
        "secret",
        "accountnumber",
        "routingnumber",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Result<string?> Serialize(object? snapshot)
    {
        if (snapshot is null)
            return Result.Success<string?>(null);

        var node = JsonSerializer.SerializeToNode(snapshot, snapshot.GetType(), JsonOptions);
        return IsSafe(node)
            ? Result.Success<string?>(node?.ToJsonString(JsonOptions))
            : Result.Failure<string?>(Rejected);
    }

    private static bool IsSafe(JsonNode? node) =>
        node switch
        {
            JsonObject obj => obj.All(property => !IsSensitiveKey(property.Key) && IsSafe(property.Value)),
            JsonArray array => array.All(IsSafe),
            JsonValue value when value.TryGetValue<string>(out var text) => text.Length <= MaxTextLength,
            _ => true,
        };

    private static bool IsSensitiveKey(string key)
    {
        var normalized = key.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
        return ExactKeys.Contains(normalized) || ContainedKeys.Any(normalized.Contains);
    }
}
