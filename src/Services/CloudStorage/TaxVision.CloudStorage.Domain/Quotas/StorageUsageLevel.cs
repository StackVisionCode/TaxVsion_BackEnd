namespace TaxVision.CloudStorage.Domain.Quotas;

/// <summary>Niveles en los que se avisa a la oficina. El 80 y el 95 son los de los avisos del CRM.</summary>
public static class StorageUsageLevel
{
    public const int None = 0;
    public const int RunningLow = 80;
    public const int AlmostFull = 95;
    public const int Full = 100;

    /// <summary>Puntos que debe bajar el uso para volver a avisar de un nivel.</summary>
    public const int RearmPoints = 5;

    /// <summary>Con menos de esto libre (o del 1 %, si es menor) ya no cabe casi nada: está lleno.</summary>
    public const long FullMarginBytes = 10L * 1024 * 1024;

    public static int Of(long occupiedBytes, long maxBytes) =>
        maxBytes - occupiedBytes <= Math.Min(maxBytes / 100, FullMarginBytes) ? Full
        : occupiedBytes * 100 >= maxBytes * AlmostFull ? AlmostFull
        : occupiedBytes * 100 >= maxBytes * RunningLow ? RunningLow
        : None;
}
