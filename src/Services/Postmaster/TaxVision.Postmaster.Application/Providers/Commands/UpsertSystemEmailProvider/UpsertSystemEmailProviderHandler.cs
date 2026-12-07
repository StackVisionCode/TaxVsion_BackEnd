using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Platform;
using TaxVision.Postmaster.Domain.Providers;
using Wolverine;

namespace TaxVision.Postmaster.Application.Providers.Commands.UpsertSystemEmailProvider;

public static class UpsertSystemEmailProviderHandler
{
    public static readonly Error CredentialsConflict = new(
        "SystemEmailProvider.CredentialsConflict",
        "Send either new credentials or clearCredentials, not both."
    );

    public static async Task<Result> Handle(
        UpsertSystemEmailProviderCommand cmd,
        ISystemEmailProviderRepository repository,
        ISecretProtector secretProtector,
        IActivityApiKeyTester apiKeyTester,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(cmd.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var newPassword = string.IsNullOrWhiteSpace(cmd.Password) ? null : cmd.Password;
        var newUsername = string.IsNullOrWhiteSpace(cmd.Username) ? null : cmd.Username;
        if (cmd.ClearCredentials && (newPassword is not null || newUsername is not null))
            return Result.Failure(CredentialsConflict);

        // SSRF: el relay lo escribe un operador; nada de la red propia ni de metadatos de nube.
        if (!string.IsNullOrWhiteSpace(cmd.Host) && !OutboundHostGuard.IsAllowedHostName(cmd.Host))
            return Result.Failure(SystemEmailProvider.HostNotAllowed);
        if (cmd.Port is < 1 or > 65535)
            return Result.Failure(SystemEmailProvider.PortInvalid);

        var existing = await repository.GetByCodeAsync(cmd.ProviderCode, ct);
        var current = existing.IsSuccess ? existing.Value : null;
        if (current?.EnsureProviderType(cmd.ProviderType) is { IsFailure: true } typeChanged)
            return typeChanged;
        var keepsPassword = newPassword is null && !cmd.ClearCredentials;
        if (current?.EnsurePasswordForHost(cmd.Host, keepsPassword) is { IsFailure: true } passwordNeeded)
            return passwordNeeded;

        // Se comprueba antes de tocar el proveedor: una llave que no sirve no reemplaza a la guardada.
        var newApiKey = string.IsNullOrWhiteSpace(cmd.ActivityApiKey) ? null : cmd.ActivityApiKey.Trim();
        if (
            newApiKey is not null
            && await ActivityApiKey.VerifyAsync(newApiKey, apiKeyTester, ct) is { IsFailure: true } keyRejected
        )
            return keyRejected;

        // Sin valor nuevo se conserva lo guardado; solo ClearCredentials lo borra.
        var credentials = cmd.ClearCredentials
            ? new Credentials(null, null)
            : new Credentials(
                newUsername ?? current?.Username,
                newPassword is null ? current?.PasswordCipher?.Cipher : secretProtector.Protect(newPassword)
            );

        // V2-F2-L09: se arma antes de tocar el proveedor; sin secretos, usuario SMTP ni remitente.
        var audit = PostmasterOperatorAudit.Build(
            cmd.Operator,
            PostmasterOperatorAudit.SystemProviderConfigured,
            PostmasterOperatorAudit.SystemProviderResource,
            cmd.ProviderCode,
            current is null ? null : Snapshot(current),
            After(current, cmd, credentials, newPassword is not null, newApiKey is not null),
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        var apiKey = newApiKey is null
            ? null
            : new ApiKey(secretProtector.Protect(newApiKey), ActivityApiKey.Hint(newApiKey));
        var result = current is not null
            ? UpdateExisting(current, cmd, credentials, apiKey)
            : await CreateNew(cmd, credentials, apiKey, repository, ct);

        if (result.IsFailure)
            return result;

        await unitOfWork.SaveChangesAsync(ct);
        await PostmasterOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }

    private sealed record Credentials(string? Username, string? PasswordCipher);

    private sealed record ApiKey(string Cipher, string Hint);

    private static object Snapshot(SystemEmailProvider provider) =>
        new
        {
            displayName = provider.DisplayName,
            providerType = provider.ProviderType.ToString(),
            host = provider.Host,
            port = provider.Port,
            useTls = provider.UseTls,
            enabled = provider.Enabled,
            rateLimitPerMinute = provider.RateLimitPerMinute,
            bulkRateLimitPerMinute = provider.BulkRateLimitPerMinute,
            credentialsConfigured = provider.PasswordCipher is not null,
            activityLookupConfigured = provider.ActivityApiKeyCipher is not null,
        };

    // Lo que queda guardado; si las credenciales cambian se dice, nunca su valor.
    private static object After(
        SystemEmailProvider? current,
        UpsertSystemEmailProviderCommand cmd,
        Credentials credentials,
        bool passwordReplaced,
        bool apiKeyReplaced
    ) =>
        new
        {
            displayName = cmd.DisplayName?.Trim(),
            providerType = (current?.ProviderType ?? cmd.ProviderType).ToString(),
            host = cmd.Host,
            port = cmd.Port,
            useTls = cmd.UseTls,
            enabled = current?.Enabled ?? true,
            rateLimitPerMinute = cmd.RateLimitPerMinute,
            bulkRateLimitPerMinute = cmd.BulkRateLimitPerMinute,
            credentialsConfigured = credentials.PasswordCipher is not null,
            credentialsChanged = passwordReplaced
                || current?.Username != credentials.Username
                || (current?.PasswordCipher is not null) != (credentials.PasswordCipher is not null),
            credentialsCleared = cmd.ClearCredentials,
            activityLookupConfigured = apiKeyReplaced || current?.ActivityApiKeyCipher is not null,
            activityLookupChanged = apiKeyReplaced,
        };

    private static Result UpdateExisting(
        SystemEmailProvider provider,
        UpsertSystemEmailProviderCommand cmd,
        Credentials credentials,
        ApiKey? apiKey
    )
    {
        var renamed = provider.Rename(cmd.DisplayName, DateTime.UtcNow);
        if (renamed.IsFailure)
            return renamed;

        var updated = provider.UpdateConnection(
            cmd.Host,
            cmd.Port,
            cmd.UseTls,
            credentials.Username,
            credentials.PasswordCipher,
            cmd.FromAddressDefault,
            cmd.FromDisplayNameDefault,
            cmd.RateLimitPerMinute,
            DateTime.UtcNow,
            cmd.BulkRateLimitPerMinute
        );
        return updated.IsFailure || apiKey is null
            ? updated
            : provider.SetActivityApiKey(apiKey.Cipher, apiKey.Hint, DateTime.UtcNow);
    }

    private static async Task<Result> CreateNew(
        UpsertSystemEmailProviderCommand cmd,
        Credentials credentials,
        ApiKey? apiKey,
        ISystemEmailProviderRepository repository,
        CancellationToken ct
    )
    {
        var createResult = SystemEmailProvider.Create(
            cmd.ProviderCode,
            cmd.DisplayName,
            cmd.ProviderType,
            cmd.FromAddressDefault,
            cmd.FromDisplayNameDefault,
            cmd.Host,
            cmd.Port,
            cmd.UseTls,
            credentials.Username,
            credentials.PasswordCipher,
            cmd.RateLimitPerMinute,
            DateTime.UtcNow,
            cmd.BulkRateLimitPerMinute
        );
        if (createResult.IsFailure)
            return Result.Failure(createResult.Error);

        if (
            apiKey is not null
            && createResult.Value.SetActivityApiKey(apiKey.Cipher, apiKey.Hint, DateTime.UtcNow)
                is { IsFailure: true } invalid
        )
            return invalid;

        await repository.AddAsync(createResult.Value, ct);
        return Result.Success();
    }
}
