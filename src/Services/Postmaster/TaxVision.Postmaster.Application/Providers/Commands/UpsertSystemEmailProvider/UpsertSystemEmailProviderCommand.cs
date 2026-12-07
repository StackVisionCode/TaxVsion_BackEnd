using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Postmaster.Domain.Providers;

namespace TaxVision.Postmaster.Application.Providers.Commands.UpsertSystemEmailProvider;

/// <summary>
/// Upsert por ProviderCode — crea si no existe, reconfigura si ya existe. Solo PlatformAdmin. Usuario o contraseña
/// nulos o en blanco conservan lo guardado; borrarlos es <paramref name="ClearCredentials"/>. La llave de consulta de
/// SMTP2GO (<paramref name="ActivityApiKey"/>) también se conserva en blanco y no la toca ClearCredentials.
/// </summary>
public sealed record UpsertSystemEmailProviderCommand(
    string ProviderCode,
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
    PlatformOperatorStamp? Operator = null,
    string? ActivityApiKey = null
);
