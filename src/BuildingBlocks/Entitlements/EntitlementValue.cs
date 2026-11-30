using System.Globalization;
using BuildingBlocks.Results;

namespace BuildingBlocks.Entitlements;

/// <summary>
/// Valor explícito de una clave, sin números mágicos: <c>Disabled</c>, <c>Enabled</c>, <c>Limited(n)</c>,
/// <c>Unlimited</c> o <c>NotConfigured</c>. <c>0</c> es cero; una clave ausente es <c>NotConfigured</c>; el
/// literal <c>unlimited</c> es <c>Unlimited</c>.
/// </summary>
public sealed record EntitlementValue
{
    public const string UnlimitedLiteral = "unlimited";

    public static EntitlementValue NotConfigured { get; } = new(EntitlementValueState.NotConfigured, null);
    public static EntitlementValue Disabled { get; } = new(EntitlementValueState.Disabled, null);
    public static EntitlementValue Enabled { get; } = new(EntitlementValueState.Enabled, null);
    public static EntitlementValue Unlimited { get; } = new(EntitlementValueState.Unlimited, null);

    public EntitlementValueState State { get; }

    /// <summary>Solo con <see cref="EntitlementValueState.Limited"/>.</summary>
    public long? Limit { get; }

    private EntitlementValue(EntitlementValueState state, long? limit)
    {
        State = state;
        Limit = limit;
    }

    public static Result<EntitlementValue> Limited(long limit) =>
        limit < 0
            ? Result.Failure<EntitlementValue>(
                new Error("EntitlementValue.Negative", "A limit cannot be negative.").WithParams(("limit", limit))
            )
            : Result.Success(new EntitlementValue(EntitlementValueState.Limited, limit));

    /// <summary>Lee el texto de la foto. Vacío o nulo = <c>NotConfigured</c>.</summary>
    public static Result<EntitlementValue> Parse(string? raw)
    {
        var text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return Result.Success(NotConfigured);
        if (IsUnlimitedLiteral(text))
            return Result.Success(Unlimited);
        if (bool.TryParse(text, out var flag))
            return Result.Success(flag ? Enabled : Disabled);
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            return Limited(number);

        return Result.Failure<EntitlementValue>(
            new Error("EntitlementValue.Invalid", "The value is not a valid entitlement value.").WithParams(
                ("value", text)
            )
        );
    }

    public static bool IsUnlimitedLiteral(string? text) =>
        string.Equals(text?.Trim(), UnlimitedLiteral, StringComparison.OrdinalIgnoreCase);
}
