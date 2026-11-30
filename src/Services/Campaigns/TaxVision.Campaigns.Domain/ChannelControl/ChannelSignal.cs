namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>
/// Umbral de una señal automática (hipótesis a validar): salta con más de <see cref="MaxRate"/> de fallos en un run de
/// al menos <see cref="MinimumAttempts"/> intentos.
/// </summary>
public sealed record ChannelSignal(int MinimumAttempts, decimal MaxRate)
{
    /// <summary>Tokens inválidos: más del 20 % en un run de 200 o más.</summary>
    public static ChannelSignal InvalidTokens { get; } = new(200, 0.20m);

    public bool IsTrippedBy(int attempted, int invalid) =>
        attempted >= MinimumAttempts && attempted > 0 && (decimal)invalid / attempted > MaxRate;
}
