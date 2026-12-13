namespace BuildingBlocks.Security;

/// <summary>
/// F3-01 (D-69): pasa a la clave actual un valor cifrado con la clave anterior. Lo usan los jobs de re-cifrado de los
/// servicios cuyo formato no guarda la versión de la clave.
/// </summary>
public interface ISecretReProtector
{
    /// <summary>
    /// <c>true</c> con el valor re-cifrado solo si el valor abre con la clave anterior; con la actual, o si no abre,
    /// <c>false</c> y no hay nada que cambiar.
    /// </summary>
    bool TryReProtect(string? protectedValue, out string reProtected);
}
