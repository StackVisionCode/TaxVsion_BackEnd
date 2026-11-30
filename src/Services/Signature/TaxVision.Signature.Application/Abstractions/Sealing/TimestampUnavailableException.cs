namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>
/// El servicio de sello de tiempo (TSA) no respondió o respondió algo que no vale. Es transitorio: el sellado se
/// reintenta y, en el último intento, se sella sin sello de tiempo (B-B) y queda registrado.
/// </summary>
public sealed class TimestampUnavailableException(string message) : Exception(message);
