using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Seed;

public sealed class SystemEmailProviderOptions
{
    public const string SectionName = "SystemEmailProvider";

    public string? DisplayName { get; init; }
    public string? Host { get; init; }
    public int? Port { get; init; }
    public bool UseTls { get; init; } = true;
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? FromAddressDefault { get; init; }
    public string? FromDisplayNameDefault { get; init; }
    public int RateLimitPerMinute { get; init; } = 60;

    /// <summary>Cupo por-minuto del stream Bulk (campañas). Debe venir seteado para que el email de
    /// campaña pueda salir: null ⇒ todo envío Bulk falla como no-configurado (ver SystemEmailProvider).</summary>
    public int? BulkRateLimitPerMinute { get; init; }
}

/// <summary>
/// Garantiza que el <see cref="SystemEmailProvider"/> "smtp-default" exista al arrancar.
/// Config-driven: si <see cref="SystemEmailProviderOptions.Host"/> viene seteado (via
/// user-secrets/env, nunca hardcodeado), reconcilia la fila en cada boot para que refleje esa
/// config (upsert), igual que <c>UpsertSystemEmailProviderHandler</c> pero sin necesitar un JWT
/// PlatformAdmin — util cuando ese acceso no esta disponible. Sin config, cae al placeholder
/// original (nunca deja el sistema sin fila). El password viaja cifrado con
/// <see cref="ISecretProtector"/> igual que en el endpoint admin.
/// </summary>
public sealed class SystemEmailProviderSeeder(
    IServiceScopeFactory scopeFactory,
    IOptions<SystemEmailProviderOptions> options,
    IOptions<Smtp2GoFeedbackOptions> smtp2Go,
    IPlatformSettings platform,
    IHostApplicationLifetime lifetime,
    ILogger<SystemEmailProviderSeeder> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    private const string DefaultProviderCode = "smtp-default";

    private readonly SystemEmailProviderOptions _options = options.Value;

    /// <summary>Copia la llave de la configuración solo si aún no hay una guardada: nunca pisa la de la consola.</summary>
    public static bool CopyActivityApiKey(
        SystemEmailProvider provider,
        string? configured,
        ISecretProtector secretProtector
    )
    {
        var apiKey = configured?.Trim();
        return provider.ActivityApiKeyCipher is null
            && !string.IsNullOrEmpty(apiKey)
            && ActivityApiKey.IsValid(apiKey)
            && provider
                .SetActivityApiKey(secretProtector.Protect(apiKey), ActivityApiKey.Hint(apiKey), DateTime.UtcNow)
                .IsSuccess;
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PostmasterDbContext>();
        var secretProtector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var existing = await dbContext.SystemEmailProviders.FirstOrDefaultAsync(
            p => p.ProviderCode == DefaultProviderCode,
            cancellationToken
        );

        // La BD es la fuente de verdad una vez el admin configura desde UI (UpsertSystemEmailProvider).
        // El seeder solo siembra cuando la fila no existe — así el deploy no pisa cambios manuales.
        if (existing is not null)
        {
            if (CopyActivityApiKey(existing, smtp2Go.Value.ApiKey, secretProtector))
                await unitOfWork.SaveChangesAsync(cancellationToken);
            logger.LogDebug(
                "SystemEmailProvider '{ProviderCode}' already exists; seeder is skipping to preserve admin edits.",
                DefaultProviderCode
            );
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            var placeholderResult = CreatePlaceholderProvider(secretProtector, platform.Current);
            if (placeholderResult.IsFailure)
            {
                logger.LogError(
                    "Failed to build placeholder SystemEmailProvider: {Error}",
                    placeholderResult.Error.Message
                );
                return;
            }

            CopyActivityApiKey(placeholderResult.Value, smtp2Go.Value.ApiKey, secretProtector);
            await dbContext.SystemEmailProviders.AddAsync(placeholderResult.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Seeded placeholder SystemEmailProvider '{ProviderCode}'.", DefaultProviderCode);
            return;
        }

        var passwordCipher = _options.Password is null ? null : secretProtector.Protect(_options.Password);
        var fromAddressDefault = _options.FromAddressDefault ?? _options.Username ?? "no-reply@taxvision.local";

        var createResult = SystemEmailProvider.Create(
            providerCode: DefaultProviderCode,
            displayName: _options.DisplayName ?? "SMTP",
            providerType: EmailProviderType.Smtp,
            fromAddressDefault: fromAddressDefault,
            fromDisplayNameDefault: _options.FromDisplayNameDefault,
            host: _options.Host,
            port: _options.Port,
            useTls: _options.UseTls,
            username: _options.Username,
            passwordCipher: passwordCipher,
            rateLimitPerMinute: _options.RateLimitPerMinute,
            createdAtUtc: DateTime.UtcNow,
            bulkRateLimitPerMinute: _options.BulkRateLimitPerMinute
        );
        if (createResult.IsFailure)
        {
            logger.LogError("Failed to build configured SystemEmailProvider: {Error}", createResult.Error.Message);
            return;
        }

        CopyActivityApiKey(createResult.Value, smtp2Go.Value.ApiKey, secretProtector);
        await dbContext.SystemEmailProviders.AddAsync(createResult.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Seeded SystemEmailProvider '{ProviderCode}' from config (host={Host}).",
            DefaultProviderCode,
            _options.Host
        );
    }

    // El placeholder solo existe mientras no hay SMTP real configurado; el remitente sale de la marca y
    // el dominio de la plataforma para no dejar uno viejo escrito.
    private static BuildingBlocks.Results.Result<SystemEmailProvider> CreatePlaceholderProvider(
        ISecretProtector secretProtector,
        PlatformSettingsSnapshot platform
    ) =>
        SystemEmailProvider.Create(
            providerCode: DefaultProviderCode,
            displayName: "Default SMTP (placeholder)",
            providerType: EmailProviderType.Smtp,
            fromAddressDefault: $"noreply@{platform.BaseDomain}",
            fromDisplayNameDefault: platform.BrandName,
            host: "localhost",
            port: 1025,
            useTls: false,
            username: null,
            passwordCipher: secretProtector.Protect("placeholder"),
            rateLimitPerMinute: 60,
            createdAtUtc: DateTime.UtcNow
        );
}
