using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.Abstractions.Payments;

/// <summary>Cifra y descifra las credenciales de los proveedores. Sin llave maestra no está disponible.</summary>
public interface IPlatformProviderSecretCipher
{
    bool IsAvailable { get; }

    string Protect(string plaintext);

    bool TryUnprotect(string stored, out string plaintext);
}

/// <summary>Vuelve a leer las credenciales de la BD (tras un cambio o en la recarga periódica).</summary>
public interface IPlatformProviderSettingsReloader
{
    Task ReloadAsync(CancellationToken ct);
}

/// <summary>Valores vigentes de un proveedor tal como se usan para cobrar (ya descifrados, solo en memoria).</summary>
public sealed record PlatformProviderSnapshot(
    PaymentProviderCode Code,
    ProviderMode Mode,
    long CredentialsVersion,
    IReadOnlyDictionary<string, string> Current,
    IReadOnlyDictionary<string, string> PreviousStillValid
);

public interface IPlatformProviderSettings
{
    PlatformProviderSnapshot? Get(PaymentProviderCode code);
}

/// <summary>Prueba de conexión de solo lectura: nunca cobra ni crea nada en el proveedor.</summary>
public interface IPlatformProviderConnectionTester
{
    /// <param name="candidate">Valores a probar antes de guardarlos; null prueba los que están en uso.</param>
    Task<PlatformProviderConnectionCheck> TestAsync(
        PaymentProviderCode code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    );
}

public enum PlatformProviderConnectionOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,

    /// <summary>El proveedor no tiene una consulta sin efectos (Intellipay).</summary>
    NotTestable = 4,

    /// <summary>No hay credenciales que probar.</summary>
    NotConfigured = 5,
}

/// <summary>Resultado sin datos del proveedor: solo qué pasó y, si se rechazó, qué campo revisar.</summary>
public sealed record PlatformProviderConnectionCheck(
    PlatformProviderConnectionOutcome Outcome,
    string? RejectedField = null
);
