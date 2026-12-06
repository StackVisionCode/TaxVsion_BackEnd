using BuildingBlocks.Results;

namespace TaxVision.Codes.Application.Abstractions;

/// <summary>
/// Guarda el código de una promoción cifrado para poder mostrarlo o enviarlo después. Cifra el código normalizado
/// (sin espacios, en mayúsculas). Nunca registra ni loguea el código en claro.
/// </summary>
public interface ICodeTokenVault
{
    string Protect(string codeToken);

    /// <summary>Falla sin lanzar si no hay valor o no se puede leer (clave distinta o dato alterado).</summary>
    Result<string> Reveal(string protectedToken);
}
