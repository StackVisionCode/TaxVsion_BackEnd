namespace TaxVision.Connectors.Application.Messages;

/// <summary>
/// Tope diario de correos automáticos por buzón (SCR-PC). Sale de la política de plataforma de Connectors (base de
/// datos, PlatformAdmin) con caché corta; sin fila, 500.
/// </summary>
public interface IAutomatedSendCapReader
{
    Task<int> GetDailyCapAsync(CancellationToken ct);
}
