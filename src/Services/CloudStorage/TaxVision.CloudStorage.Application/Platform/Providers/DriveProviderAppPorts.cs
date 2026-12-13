using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Platform.Providers;

public interface IDriveProviderAppRepository
{
    /// <summary>De la más antigua a la más nueva.</summary>
    Task<IReadOnlyList<DriveProviderApp>> ListAsync(CancellationToken ct);

    Task<DriveProviderApp?> GetAsync(Guid id, CancellationToken ct);

    void Add(DriveProviderApp app);

    void Remove(DriveProviderApp app);

    /// <summary>Drives que aún guardan su permiso, por app (client id en minúsculas). Cruza oficinas: solo conteos.</summary>
    Task<IReadOnlyDictionary<(string Provider, string ClientId), int>> CountDrivesAsync(CancellationToken ct);

    /// <summary>Las conexiones de antes de guardar la app usaban la más antigua: se anota una sola vez.</summary>
    Task<int> TagUntaggedConnectionsAsync(string provider, string clientId, CancellationToken ct);
}

/// <summary>Una app lista para usar: descifrada y solo en memoria.</summary>
public sealed record DriveAppCredentials(string Provider, string ClientId, string ClientSecret, bool IsCurrent)
{
    // Nunca escribe el secreto si alguien la registra en un log.
    public override string ToString() => $"{Provider} app {ClientId}";
}

/// <summary>Las apps vigentes y retiradas. Sin nada guardado usa la de la configuración, como antes.</summary>
public interface IDriveProviderApps
{
    /// <summary>La que usan las conexiones nuevas.</summary>
    Result<DriveAppCredentials> Current(string provider);

    /// <summary>
    /// La app con la que se conectó un drive (null = conexión de antes de guardarlo). Un fallo aquí es temporal o de la
    /// plataforma: nunca se castiga a la conexión de la oficina.
    /// </summary>
    Task<Result<DriveAppCredentials>> FindAsync(string provider, string? clientId, CancellationToken ct);
}

public static class DriveProviderAppLookupErrors
{
    public static readonly Error NotConfigured = new(
        "DriveProviderApp.NotConfigured",
        "Connecting drives with this provider is not available right now."
    );

    public static readonly Error Unavailable = new(
        "DriveProviderApp.Unavailable",
        "The app this drive was connected with can't be read right now."
    );
}

/// <summary>Vuelve a leer las apps de la base (tras un cambio o en la recarga periódica). false = no se pudo.</summary>
public interface IDriveProviderAppsReloader
{
    Task<bool> ReloadAsync(CancellationToken ct);
}

public enum DriveProviderConnectionOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,
    NotConfigured = 4,
}

/// <summary>Resultado sin datos del proveedor: qué pasó y, si se rechazó, qué campo revisar (null = no lo dice).</summary>
public sealed record DriveProviderConnectionCheck(DriveProviderConnectionOutcome Outcome, string? RejectedField = null);

/// <summary>Comprueba el id y el secreto contra el proveedor. No conecta ni lee ningún drive.</summary>
public interface IDriveProviderAppTester
{
    Task<DriveProviderConnectionCheck> TestAsync(
        string provider,
        string clientId,
        string clientSecret,
        CancellationToken ct
    );
}

/// <summary>Dirección de retorno que hay que registrar en la app del proveedor. Sale del dominio, no es secreta.</summary>
public interface IDriveProviderUrlReader
{
    IReadOnlyList<string> RedirectsFor(string provider);
}

/// <summary>Tras el commit, esta réplica vuelve a leer; las demás lo hacen en su recarga periódica.</summary>
public static class DriveProviderAppsChangedHandler
{
    public static Task Handle(
        DriveProviderAppsChanged changed,
        IDriveProviderAppsReloader reloader,
        CancellationToken ct
    ) => reloader.ReloadAsync(ct);
}
