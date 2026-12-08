namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Cuánto de la ruta es recorrido registrado. Un salto largo entre dos puntos se mide en línea recta, así que las
/// millas pueden quedar cortas. App y CRM usan el mismo límite para dibujar el tramo.
/// </summary>
public static class TripRouteQuality
{
    public const double GapMeters = 250;
    private const double IncompleteShare = 0.10;

    /// <summary>
    /// <paramref name="gapMeters"/> es null en los viajes anteriores a la medición: ahí decide la distancia media
    /// entre puntos.
    /// </summary>
    public static bool IsIncomplete(double distanceMeters, double? gapMeters, long lastPointSequence) =>
        gapMeters is { } gaps
            ? gaps > distanceMeters * IncompleteShare
            : distanceMeters > GapMeters * Math.Max(1, lastPointSequence);
}
