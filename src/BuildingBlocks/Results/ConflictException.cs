namespace BuildingBlocks.Results;

public sealed class ConflictException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;

    /// <summary>Datos del mensaje; el middleware los manda en <c>params</c> solo si tienen valor.</summary>
    public IReadOnlyDictionary<string, object?>? Params { get; init; }
}
