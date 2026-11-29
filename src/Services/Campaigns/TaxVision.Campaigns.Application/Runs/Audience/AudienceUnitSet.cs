using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Audience;

/// <summary>
/// Unidades de una audiencia con dedupe por <c>canal|destino</c> (en Push e In-App el destino es el cliente). Una
/// exclusión queda como unidad <c>Skipped</c> con su motivo, una por persona y canal.
/// </summary>
internal sealed class AudienceUnitSet
{
    private readonly List<RunRecipientDraft> _units = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public IReadOnlyList<RunRecipientDraft> Units => _units;

    public void Add(string destination, RunRecipientDraft unit)
    {
        if (_seen.Add($"{unit.Channel}|{destination}"))
            _units.Add(unit);
    }

    public void Skip(string identity, RunRecipientDraft unit, string reason)
    {
        if (_seen.Add($"{unit.Channel}|skip|{identity}"))
            _units.Add(unit with { SkipReason = reason });
    }
}
