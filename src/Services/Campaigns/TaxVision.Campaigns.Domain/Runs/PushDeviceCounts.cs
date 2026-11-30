namespace TaxVision.Campaigns.Domain.Runs;

/// <summary>
/// Dispositivos de un envío Push según Notification: a cuántos se intentó y cuántos aceptó el proveedor. Nunca dice
/// «entregado»: el proveedor no informa la entrega al dispositivo.
/// </summary>
public sealed record PushDeviceCounts
{
    private PushDeviceCounts(int attempted, int accepted)
    {
        Attempted = attempted;
        Accepted = accepted;
    }

    public int Attempted { get; }
    public int Accepted { get; }

    /// <summary>Null si falta el dato o no cuadra (aceptados fuera de 0..intentados): no se inventa un número.</summary>
    public static PushDeviceCounts? From(int? attempted, int? accepted) =>
        attempted is { } tried && accepted is { } ok && tried >= 0 && ok >= 0 && ok <= tried
            ? new PushDeviceCounts(tried, ok)
            : null;
}
