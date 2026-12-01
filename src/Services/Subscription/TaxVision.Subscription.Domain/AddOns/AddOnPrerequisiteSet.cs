using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Lo que la oficina debe tener en True para que el add-on sirva: todas las de <see cref="AllOf"/> y, si hay, al menos
/// una de <see cref="AnyOf"/> (p. ej. portal o app del cliente). Vive en la definición del add-on (dato, no código).
/// </summary>
public sealed record AddOnPrerequisiteSet
{
    public const int MaxKeys = 10;

    public static AddOnPrerequisiteSet None { get; } = new([], []);

    private AddOnPrerequisiteSet(IReadOnlyList<string> allOf, IReadOnlyList<string> anyOf)
    {
        AllOf = allOf;
        AnyOf = anyOf;
    }

    public IReadOnlyList<string> AllOf { get; }
    public IReadOnlyList<string> AnyOf { get; }

    public bool IsEmpty => AllOf.Count == 0 && AnyOf.Count == 0;

    /// <summary>Lo ya guardado en la definición (validado al guardarlo).</summary>
    internal static AddOnPrerequisiteSet FromStored(IReadOnlyList<string> allOf, IReadOnlyList<string> anyOf) =>
        new(allOf, anyOf);

    public static Result<AddOnPrerequisiteSet> Create(IEnumerable<string>? allOf, IEnumerable<string>? anyOf)
    {
        var all = Normalize(allOf);
        var any = Normalize(anyOf);
        if (all.IsFailure || any.IsFailure)
            return Result.Failure<AddOnPrerequisiteSet>(all.IsFailure ? all.Error : any.Error);
        return Result.Success(new AddOnPrerequisiteSet(all.Value, any.Value));
    }

    /// <summary>La primera clave que falta, o null si la oficina cumple.</summary>
    public string? MissingIn(IReadOnlyDictionary<string, string> values)
    {
        foreach (var key in AllOf)
            if (!IsOn(values, key))
                return key;
        if (AnyOf.Count > 0 && !AnyOf.Any(key => IsOn(values, key)))
            return AnyOf[0];
        return null;
    }

    private static bool IsOn(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && bool.TryParse(value, out var on) && on;

    private static Result<IReadOnlyList<string>> Normalize(IEnumerable<string>? keys)
    {
        var list = new List<string>();
        foreach (var raw in keys ?? [])
        {
            var key = EntitlementKey.Create(raw?.Trim() ?? string.Empty);
            if (key.IsFailure)
                return Result.Failure<IReadOnlyList<string>>(key.Error);
            if (!list.Contains(key.Value.Value, StringComparer.Ordinal))
                list.Add(key.Value.Value);
        }

        return list.Count > MaxKeys
            ? Result.Failure<IReadOnlyList<string>>(
                new Error("AddOn.TooManyPrerequisites", "An add-on can list at most 10 prerequisite keys.")
            )
            : Result.Success<IReadOnlyList<string>>(list);
    }
}
