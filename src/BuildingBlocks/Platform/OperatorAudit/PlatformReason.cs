using BuildingBlocks.Results;

namespace BuildingBlocks.Platform.OperatorAudit;

/// <summary>Motivo que escribe un operador de plataforma: de 10 a 500 caracteres, sin espacios sobrantes.</summary>
public sealed record PlatformReason
{
    public const int MinLength = 10;
    public const int MaxLength = 500;

    public static readonly Error Invalid = new(
        "Platform.ReasonInvalid",
        $"A reason of {MinLength} to {MaxLength} characters is required."
    );

    private PlatformReason(string value) => Value = value;

    public string Value { get; }

    public static Result<PlatformReason> Create(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;
        return trimmed.Length is < MinLength or > MaxLength
            ? Result.Failure<PlatformReason>(Invalid)
            : Result.Success(new PlatformReason(trimmed));
    }

    public override string ToString() => Value;
}
