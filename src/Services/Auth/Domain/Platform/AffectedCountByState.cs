using System.Text.Json;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Personas afectadas por estado de residencia (código USPS → conteo). Solo conteos: nunca nombres ni identificadores.
/// </summary>
public sealed class AffectedCountByState : IEquatable<AffectedCountByState>
{
    // Tope por estado: el total de una oficina cabe en un int.
    public const int MaxCount = 10_000_000;

    private readonly SortedDictionary<string, int> _counts;

    private AffectedCountByState(SortedDictionary<string, int> counts) => _counts = counts;

    public static AffectedCountByState Empty { get; } = new(new SortedDictionary<string, int>(StringComparer.Ordinal));

    public IReadOnlyDictionary<string, int> Counts => _counts;

    public int Total => _counts.Values.Sum();

    public static Result<AffectedCountByState> Create(IReadOnlyDictionary<string, int>? counts)
    {
        var normalized = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (rawState, count) in counts ?? new Dictionary<string, int>())
        {
            var state = rawState?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!UsStateCodes.IsValid(state) || normalized.ContainsKey(state))
                return Result.Failure<AffectedCountByState>(SecurityIncidentErrors.InvalidState);
            if (count is < 0 or > MaxCount)
                return Result.Failure<AffectedCountByState>(SecurityIncidentErrors.InvalidCount);
            // Un cero no aporta nada al alcance.
            if (count > 0)
                normalized[state] = count;
        }
        return Result.Success(new AffectedCountByState(normalized));
    }

    public string ToJson() => JsonSerializer.Serialize(_counts);

    // Solo para leer lo guardado: ya pasó la validación al crearse.
    public static AffectedCountByState FromJson(string json) =>
        new(
            new SortedDictionary<string, int>(
                JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? [],
                StringComparer.Ordinal
            )
        );

    public bool Equals(AffectedCountByState? other) => other is not null && ToJson() == other.ToJson();

    public override bool Equals(object? obj) => Equals(obj as AffectedCountByState);

    public override int GetHashCode() => ToJson().GetHashCode(StringComparison.Ordinal);
}
