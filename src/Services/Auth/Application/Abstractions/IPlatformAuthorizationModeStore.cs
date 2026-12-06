namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Copia del modo que lee la flota (Redis).</summary>
public sealed record PlatformAuthorizationModeSnapshot(
    long Version,
    string GlobalMode,
    IReadOnlyDictionary<string, string> ServiceModes
);

public interface IPlatformAuthorizationModeStore
{
    /// <summary>Escribe solo si la versión es mayor que la guardada. Devuelve si escribió.</summary>
    Task<bool> WriteIfNewerAsync(PlatformAuthorizationModeSnapshot snapshot, CancellationToken ct);

    Task<PlatformAuthorizationModeSnapshot?> ReadAsync(CancellationToken ct);
}
