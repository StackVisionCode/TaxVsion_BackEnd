using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Postmaster.Domain.ValueObjects;

namespace TaxVision.Postmaster.Domain.Providers;

public enum EmailProviderType
{
    Smtp,
    GmailSend,
    GraphSend,
}

/// <summary>
/// Configuración global de un proveedor de envío disponible a todos los tenants (ej: SMTP relay
/// corporativo). Deriva de <see cref="BaseEntity"/> (no de <c>TenantEntity</c>) porque es cross-tenant
/// — mismo criterio que <c>EmailProviderConfiguration</c> en Notification para el scope System.
/// </summary>
/// <remarks>
/// El password ya llega cifrado (<paramref name="passwordCipher"/> en <see cref="Create"/>) — el
/// dominio no conoce el mecanismo de cifrado, esa responsabilidad vive en Application/Infrastructure
/// vía <c>ISecretProtector</c>.
/// </remarks>
public sealed class SystemEmailProvider : BaseEntity
{
    private SystemEmailProvider() { }

    public static readonly Error ProviderTypeImmutable = new(
        "SystemEmailProvider.ProviderTypeImmutable",
        "The provider type cannot change. Create a provider with another code instead."
    );

    public static readonly Error HostNotAllowed = new(
        "SystemEmailProvider.HostNotAllowed",
        "The host must be a public SMTP server, not an internal, private, loopback or metadata address."
    );

    public static readonly Error PasswordRequired = new(
        "SystemEmailProvider.PasswordRequired",
        "Type the password again to change the host."
    );

    public static readonly Error PortInvalid = new("SystemEmailProvider.Port", "Port must be between 1 and 65535.");

    public string ProviderCode { get; private set; } = default!;
    public string DisplayName { get; private set; } = default!;
    public EmailProviderType ProviderType { get; private set; }
    public string? Host { get; private set; }
    public int? Port { get; private set; }
    public bool UseTls { get; private set; }
    public string? Username { get; private set; }
    public EncryptedSecret? PasswordCipher { get; private set; }

    /// <summary>
    /// Llave opcional de SMTP2GO, ya cifrada, para consultar entregas, aperturas y clics si el webhook falla. No
    /// interviene en el envío.
    /// </summary>
    public EncryptedSecret? ActivityApiKeyCipher { get; private set; }

    /// <summary>Últimos 4 de la llave, para reconocerla en la consola.</summary>
    public string? ActivityApiKeyHint { get; private set; }
    public string FromAddressDefault { get; private set; } = default!;
    public string? FromDisplayNameDefault { get; private set; }
    public int RateLimitPerMinute { get; private set; }

    /// <summary>
    /// Cupo por-minuto de la partición <see cref="Sending.EmailStream.Bulk"/> (envíos masivos, ej.
    /// campañas) — separado de <see cref="RateLimitPerMinute"/> (partición Transactional) para que un
    /// stream nunca compita por la cuota del otro. Null hasta que un admin lo configure explícitamente
    /// — mientras esté null, cualquier envío Bulk falla como no-configurado en vez de compartir
    /// presupuesto en silencio con el tráfico transaccional.
    /// </summary>
    public int? BulkRateLimitPerMinute { get; private set; }
    public bool Enabled { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static Result<SystemEmailProvider> Create(
        string providerCode,
        string displayName,
        EmailProviderType providerType,
        string fromAddressDefault,
        string? fromDisplayNameDefault,
        string? host,
        int? port,
        bool useTls,
        string? username,
        string? passwordCipher,
        int rateLimitPerMinute,
        DateTime createdAtUtc,
        int? bulkRateLimitPerMinute = null
    )
    {
        if (string.IsNullOrWhiteSpace(providerCode) || providerCode.Length > 50)
            return Result.Failure<SystemEmailProvider>(
                new Error("SystemEmailProvider.ProviderCode", "ProviderCode is required and must be at most 50 chars.")
            );

        if (string.IsNullOrWhiteSpace(displayName))
            return Result.Failure<SystemEmailProvider>(
                new Error("SystemEmailProvider.DisplayName", "DisplayName is required.")
            );

        if (string.IsNullOrWhiteSpace(fromAddressDefault) || !fromAddressDefault.Contains('@'))
            return Result.Failure<SystemEmailProvider>(
                new Error("SystemEmailProvider.FromAddressDefault", "A valid FromAddressDefault is required.")
            );

        if (providerType == EmailProviderType.Smtp && string.IsNullOrWhiteSpace(host))
            return Result.Failure<SystemEmailProvider>(
                new Error("SystemEmailProvider.Host", "Host is required for Smtp provider type.")
            );

        if (rateLimitPerMinute <= 0)
            return Result.Failure<SystemEmailProvider>(
                new Error("SystemEmailProvider.RateLimitPerMinute", "RateLimitPerMinute must be greater than zero.")
            );

        if (bulkRateLimitPerMinute is <= 0)
            return Result.Failure<SystemEmailProvider>(
                new Error(
                    "SystemEmailProvider.BulkRateLimitPerMinute",
                    "BulkRateLimitPerMinute must be greater than zero when provided."
                )
            );

        var secretResult = ToEncryptedSecret(passwordCipher);
        if (secretResult.IsFailure)
            return Result.Failure<SystemEmailProvider>(secretResult.Error);

        var provider = new SystemEmailProvider
        {
            Id = Guid.NewGuid(),
            ProviderCode = providerCode.Trim(),
            DisplayName = displayName.Trim(),
            ProviderType = providerType,
            FromAddressDefault = fromAddressDefault.Trim().ToLowerInvariant(),
            FromDisplayNameDefault = fromDisplayNameDefault,
            Host = host,
            Port = port,
            UseTls = useTls,
            Username = username,
            PasswordCipher = secretResult.Value,
            RateLimitPerMinute = rateLimitPerMinute,
            BulkRateLimitPerMinute = bulkRateLimitPerMinute,
            Enabled = true,
            CreatedAtUtc = createdAtUtc,
        };
        return Result.Success(provider);
    }

    /// <summary>Reconfigura los datos de conexión SMTP. Una sola acción de negocio coherente.</summary>
    public Result UpdateConnection(
        string? host,
        int? port,
        bool useTls,
        string? username,
        string? passwordCipher,
        string fromAddressDefault,
        string? fromDisplayNameDefault,
        int rateLimitPerMinute,
        DateTime updatedAtUtc,
        int? bulkRateLimitPerMinute = null
    )
    {
        if (ProviderType == EmailProviderType.Smtp && string.IsNullOrWhiteSpace(host))
            return Result.Failure(new Error("SystemEmailProvider.Host", "Host is required for Smtp provider type."));

        if (string.IsNullOrWhiteSpace(fromAddressDefault) || !fromAddressDefault.Contains('@'))
            return Result.Failure(
                new Error("SystemEmailProvider.FromAddressDefault", "A valid FromAddressDefault is required.")
            );

        if (rateLimitPerMinute <= 0)
            return Result.Failure(
                new Error("SystemEmailProvider.RateLimitPerMinute", "RateLimitPerMinute must be greater than zero.")
            );

        if (bulkRateLimitPerMinute is <= 0)
            return Result.Failure(
                new Error(
                    "SystemEmailProvider.BulkRateLimitPerMinute",
                    "BulkRateLimitPerMinute must be greater than zero when provided."
                )
            );

        var secretResult = ToEncryptedSecret(passwordCipher);
        if (secretResult.IsFailure)
            return Result.Failure(secretResult.Error);

        Host = host;
        Port = port;
        UseTls = useTls;
        Username = username;
        PasswordCipher = secretResult.Value;
        FromAddressDefault = fromAddressDefault.Trim().ToLowerInvariant();
        FromDisplayNameDefault = fromDisplayNameDefault;
        RateLimitPerMinute = rateLimitPerMinute;
        BulkRateLimitPerMinute = bulkRateLimitPerMinute;
        UpdatedAtUtc = updatedAtUtc;
        return Result.Success();
    }

    public Result SetActivityApiKey(string cipher, string hint, DateTime updatedAtUtc)
    {
        var secret = EncryptedSecret.Create(cipher);
        if (secret.IsFailure)
            return Result.Failure(secret.Error);

        ActivityApiKeyCipher = secret.Value;
        ActivityApiKeyHint = hint;
        UpdatedAtUtc = updatedAtUtc;
        return Result.Success();
    }

    /// <summary>El tipo queda fijo desde el alta: un relay SMTP no se vuelve Gmail o Graph.</summary>
    public Result EnsureProviderType(EmailProviderType providerType) =>
        providerType == ProviderType ? Result.Success() : Result.Failure(ProviderTypeImmutable);

    /// <summary>La contraseña guardada nunca se envía a un servidor distinto: hay que escribirla de nuevo o borrarla.</summary>
    public Result EnsurePasswordForHost(string? host, bool keepsPassword) =>
        keepsPassword
        && PasswordCipher is not null
        && !string.IsNullOrWhiteSpace(host)
        && !string.Equals(host.Trim(), Host?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Result.Failure(PasswordRequired)
            : Result.Success();

    public Result Rename(string displayName, DateTime updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return Result.Failure(new Error("SystemEmailProvider.DisplayName", "DisplayName is required."));

        DisplayName = displayName.Trim();
        UpdatedAtUtc = updatedAtUtc;
        return Result.Success();
    }

    private static Result<EncryptedSecret?> ToEncryptedSecret(string? cipher)
    {
        if (cipher is null)
            return Result.Success<EncryptedSecret?>(null);

        var result = EncryptedSecret.Create(cipher);
        return result.IsFailure
            ? Result.Failure<EncryptedSecret?>(result.Error)
            : Result.Success<EncryptedSecret?>(result.Value);
    }

    public void Enable(DateTime updatedAtUtc)
    {
        Enabled = true;
        UpdatedAtUtc = updatedAtUtc;
    }

    public void Disable(DateTime updatedAtUtc)
    {
        Enabled = false;
        UpdatedAtUtc = updatedAtUtc;
    }
}
