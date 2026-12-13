using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.Platform.Providers;

public interface IMailProviderAppRepository
{
    Task<IReadOnlyList<MailProviderApp>> ListAsync(CancellationToken ct);

    Task<MailProviderApp?> GetAsync(Guid id, CancellationToken ct);

    Task AddAsync(MailProviderApp app, CancellationToken ct);

    void Remove(MailProviderApp app);

    /// <summary>Buzones con una conexión viva por app (client id en minúsculas). Cruza oficinas: solo conteos.</summary>
    Task<IReadOnlyDictionary<(ProviderCode Provider, string ClientId), int>> CountMailboxesAsync(CancellationToken ct);
}

/// <summary>Una app lista para usar: descifrada y solo en memoria.</summary>
public sealed record MailAppCredentials(
    ProviderCode Provider,
    string ClientId,
    string ClientSecret,
    string DirectoryId,
    string? PushTopic,
    string? PushAudience,
    string? NotificationSecret,
    bool IsCurrent
)
{
    // Nunca escribe los secretos si alguien la registra en un log.
    public override string ToString() => $"{Provider} app {ClientId}";
}

/// <summary>Las apps vigentes y retiradas. Sin nada guardado usa la de la configuración, como antes.</summary>
public interface IMailProviderApps
{
    /// <summary>La que usan las conexiones nuevas.</summary>
    Result<MailAppCredentials> Current(ProviderCode provider);

    /// <summary>La app con la que se conectó un buzón. Si no la conoce vuelve a leer antes de darla por perdida.</summary>
    Task<Result<MailAppCredentials>> FindAsync(ProviderCode provider, string clientId, CancellationToken ct);

    /// <summary>Todas, para validar los avisos de buzones conectados con cualquiera de ellas.</summary>
    IReadOnlyList<MailAppCredentials> All(ProviderCode provider);
}

public static class MailProviderAppLookupErrors
{
    public const string UnknownCode = "MailProviderApp.Unknown";

    public static readonly Error NotConfigured = new(
        "MailProviderApp.NotConfigured",
        "Connecting mailboxes with this provider is not available right now."
    );

    /// <summary>No existe en ningún lado: el buzón solo se recupera reconectándolo.</summary>
    public static readonly Error Unknown = new(
        UnknownCode,
        "The app this mailbox was connected with no longer exists. Reconnect the mailbox."
    );

    /// <summary>No se pudo leer (base o llave): es temporal y nunca se castiga al buzón.</summary>
    public static readonly Error Unavailable = new(
        "MailProviderApp.Unavailable",
        "The app this mailbox was connected with can't be read right now."
    );
}

/// <summary>Vuelve a leer las apps de la base (tras un cambio o en la recarga periódica). false = no se pudo.</summary>
public interface IMailProviderAppsReloader
{
    Task<bool> ReloadAsync(CancellationToken ct);
}

public enum MailProviderConnectionOutcome
{
    Succeeded = 1,
    Rejected = 2,
    Unreachable = 3,
    NotConfigured = 4,
}

/// <summary>Resultado sin datos del proveedor: qué pasó y, si se rechazó, qué campo revisar.</summary>
public sealed record MailProviderConnectionCheck(MailProviderConnectionOutcome Outcome, string? RejectedField = null);

/// <summary>Comprueba el id y el secreto contra el proveedor. No conecta ni lee ningún buzón.</summary>
public interface IMailProviderAppTester
{
    Task<MailProviderConnectionCheck> TestAsync(
        ProviderCode provider,
        string clientId,
        string clientSecret,
        string? directoryId,
        CancellationToken ct
    );
}

/// <summary>Direcciones de este servicio que hay que registrar en la app del proveedor. Salen del dominio, no son secretas.</summary>
public sealed record MailProviderUrls(IReadOnlyList<string> Redirects, IReadOnlyList<string> Webhooks);

public interface IMailProviderUrlReader
{
    MailProviderUrls For(ProviderCode provider);
}

/// <summary>Tras el commit, esta réplica vuelve a leer; las demás lo hacen en su recarga periódica.</summary>
public static class MailProviderAppsChangedHandler
{
    public static Task Handle(
        MailProviderAppsChanged changed,
        IMailProviderAppsReloader reloader,
        CancellationToken ct
    ) => reloader.ReloadAsync(ct);
}
