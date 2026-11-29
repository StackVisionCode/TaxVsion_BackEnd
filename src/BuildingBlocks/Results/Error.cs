using System.Text.Json.Serialization;

namespace BuildingBlocks.Results;

public sealed record Error(string Code, string Message)
{
    public static readonly Error None = new(string.Empty, string.Empty);

    /// <summary>Espera real antes de reintentar, para errores de throttle de dominio. Viaja en el body
    /// como <c>retryAfterSeconds</c> y en la cabecera <c>Retry-After</c>, igual que los limiters HTTP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterSeconds { get; init; }

    /// <summary>Motivo legible por el cliente (p. ej. por qué se cortó la sesión). Opcional: viaja como <c>reason</c>
    /// en la raíz del body solo si tiene valor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }

    /// <summary>Datos crudos del mensaje (camelCase) para que el cliente arme el texto en su idioma. Viaja como
    /// <c>params</c> solo si tiene valor y no cuenta en la igualdad.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? Params { get; init; }

    public Error WithParams(params (string Name, object? Value)[] values) =>
        this with
        {
            Params = values.ToDictionary(v => v.Name, v => v.Value),
        };

    // Igualdad del record sin Params: un diccionario compararía por referencia.
    public bool Equals(Error? other) =>
        other is not null
        && Code == other.Code
        && Message == other.Message
        && RetryAfterSeconds == other.RetryAfterSeconds
        && Reason == other.Reason;

    public override int GetHashCode() => HashCode.Combine(Code, Message, RetryAfterSeconds, Reason);

    public Error WithRetryAfter(TimeSpan wait) =>
        this with
        {
            RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)),
        };
}
