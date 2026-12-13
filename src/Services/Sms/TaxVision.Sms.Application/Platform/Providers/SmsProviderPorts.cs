using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Application.Platform.Providers;

public interface ISmsProviderAccountRepository
{
    Task<IReadOnlyList<SmsProviderAccount>> ListAsync(CancellationToken ct);

    Task<SmsProviderAccount?> GetAsync(string code, CancellationToken ct);

    Task AddAsync(SmsProviderAccount account, CancellationToken ct);

    Task<SmsRoutingPolicy?> GetRoutingAsync(CancellationToken ct);

    Task AddRoutingAsync(SmsRoutingPolicy policy, CancellationToken ct);
}

/// <summary>Cifra y descifra las credenciales de los proveedores. Sin llave maestra no está disponible.</summary>
public interface ISmsProviderSecretCipher
{
    bool IsAvailable { get; }

    string Protect(string plaintext);

    bool TryUnprotect(string stored, out string plaintext);
}

/// <summary>Vuelve a leer las cuentas y el orden de la BD (tras un cambio o en la recarga periódica).</summary>
public interface ISmsProviderSettingsReloader
{
    Task ReloadAsync(CancellationToken ct);
}

/// <summary>Orden en uso ahora mismo: el guardado o, sin guardar, el de la configuración.</summary>
public interface ISmsRoutingInUse
{
    IReadOnlyList<string> Order { get; }

    /// <summary>Sin guardar: número aparte solo si un proveedor del orden lo tiene configurado.</summary>
    SmsCodeSending CodeSending { get; }
}

public enum SmsProviderConnectionOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,

    /// <summary>El proveedor no tiene una consulta sin efectos (genérico, Textmaxx).</summary>
    NotTestable = 4,

    /// <summary>No hay credenciales que probar.</summary>
    NotConfigured = 5,
}

/// <summary>Resultado sin datos del proveedor: solo qué pasó y, si se rechazó, qué campo revisar.</summary>
public sealed record SmsProviderConnectionCheck(SmsProviderConnectionOutcome Outcome, string? RejectedField = null);

/// <summary>Prueba de conexión de solo lectura: nunca envía un SMS.</summary>
public interface ISmsProviderConnectionTester
{
    /// <param name="candidate">Valores a probar antes de guardarlos; null prueba los que están en uso.</param>
    Task<SmsProviderConnectionCheck> TestAsync(
        string code,
        IReadOnlyDictionary<string, string>? candidate,
        CancellationToken ct
    );
}

/// <summary>Tras el commit, esta réplica vuelve a leer; las demás lo hacen en su recarga periódica.</summary>
public static class SmsProviderSettingsChangedHandler
{
    public static Task Handle(
        SmsProviderSettingsChanged changed,
        ISmsProviderSettingsReloader reloader,
        CancellationToken ct
    ) => reloader.ReloadAsync(ct);
}
