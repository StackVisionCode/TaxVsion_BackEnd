namespace TaxVision.FinancialInsights.Domain.Imports;

/// <summary>
/// Lo que quedó sin leer de un documento analizado: páginas cuyo tramo no se completó y sugerencias del modelo que
/// no se pudieron guardar. Así el preparador sabe que puede faltar algo y cuánto.
/// </summary>
public sealed record DocumentReadGaps(int UnreadPages, int DiscardedSuggestions)
{
    public int UnreadPages { get; } = Math.Max(0, UnreadPages);
    public int DiscardedSuggestions { get; } = Math.Max(0, DiscardedSuggestions);

    public bool Any => UnreadPages > 0 || DiscardedSuggestions > 0;
}
