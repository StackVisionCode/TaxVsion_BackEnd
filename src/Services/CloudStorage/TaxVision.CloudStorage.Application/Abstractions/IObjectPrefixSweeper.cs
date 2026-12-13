namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>
/// F2-01 (CP-01 paso 3): borra todo lo que hay bajo un prefijo (todas las versiones), salvo las claves de
/// <paramref name="keep"/>. Lo usa la purga de oficina para lo que quedó en el almacenamiento sin fila.
/// </summary>
public interface IObjectPrefixSweeper
{
    /// <summary>Devuelve cuántas claves borró.</summary>
    Task<int> DeleteUnderPrefixAsync(string bucket, string prefix, IReadOnlySet<string> keep, CancellationToken ct);
}
