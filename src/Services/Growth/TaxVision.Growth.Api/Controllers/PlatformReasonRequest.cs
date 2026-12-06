namespace TaxVision.Growth.Api.Controllers;

/// <summary>Cuerpo de una acción de plataforma sin otros datos: solo el motivo del operador (10–500).</summary>
public sealed record PlatformReasonRequest(string? Reason);
