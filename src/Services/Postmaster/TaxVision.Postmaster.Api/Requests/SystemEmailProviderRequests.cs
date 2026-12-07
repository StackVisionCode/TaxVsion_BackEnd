using TaxVision.Postmaster.Domain.Providers;

namespace TaxVision.Postmaster.Api.Requests;

/// <summary>
/// Cuerpo del upsert del proveedor "default" de plataforma (PlatformAdmin-only). Usuario o contraseña nulos conservan
/// lo guardado; <see cref="ClearCredentials"/> los borra. <see cref="Reason"/>: 10–500.
/// </summary>
public sealed record UpsertSystemEmailProviderRequest(
    string DisplayName,
    EmailProviderType ProviderType,
    string FromAddressDefault,
    string? FromDisplayNameDefault,
    string? Host,
    int? Port,
    bool UseTls,
    string? Username,
    string? Password,
    int RateLimitPerMinute,
    int? BulkRateLimitPerMinute = null,
    string? Reason = null,
    bool ClearCredentials = false,
    string? ActivityApiKey = null
);
