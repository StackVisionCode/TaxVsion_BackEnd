using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Domain.Platform;
using Wolverine;

namespace TaxVision.Signature.Application.Platform;

public interface ISignaturePlatformSettingsRepository
{
    /// <summary>Sin seguimiento: para leer los valores vigentes.</summary>
    Task<SignaturePlatformSettings?> GetAsync(CancellationToken ct);

    /// <summary>Con seguimiento: para que PlatformAdmin los cambie.</summary>
    Task<SignaturePlatformSettings?> GetForUpdateAsync(CancellationToken ct);
}

/// <summary>Valores de plataforma vigentes (fila única en BD, caché por réplica de 60 s).</summary>
public interface ISignaturePlatformSettingsProvider
{
    Task<SignaturePlatformSettings> GetAsync(CancellationToken ct);

    void Invalidate();
}

public sealed class SignaturePlatformSettingsProvider(
    ISignaturePlatformSettingsRepository repository,
    SignaturePlatformSettingsCache cache
) : ISignaturePlatformSettingsProvider
{
    public async Task<SignaturePlatformSettings> GetAsync(CancellationToken ct)
    {
        if (cache.TryGet(DateTime.UtcNow, out var cached))
            return cached;

        // Sin fila (entorno sin migrar) se usan los mismos valores que siembra la migración.
        var settings = await repository.GetAsync(ct) ?? SignaturePlatformSettings.Defaults();
        cache.Set(settings, DateTime.UtcNow);
        return settings;
    }

    public void Invalidate() => cache.Invalidate();
}

public sealed class SignaturePlatformSettingsCache
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromSeconds(60);

    private (SignaturePlatformSettings Settings, DateTime ExpiresAtUtc)? _entry;

    public bool TryGet(DateTime nowUtc, out SignaturePlatformSettings settings)
    {
        if (_entry is { } entry && entry.ExpiresAtUtc > nowUtc)
        {
            settings = entry.Settings;
            return true;
        }
        settings = default!;
        return false;
    }

    public void Set(SignaturePlatformSettings settings, DateTime nowUtc) => _entry = (settings, nowUtc + TimeToLive);

    public void Invalidate() => _entry = null;
}

// ------------------------------------------------------------------
// PlatformAdmin: ver y cambiar
// ------------------------------------------------------------------

public sealed record GetSignaturePlatformSettingsQuery;

public sealed record UpdateSignaturePlatformSettingsCommand(
    int OtpLength,
    int OtpLifetimeMinutes,
    int OtpResendCooldownSeconds,
    int MaxVerificationAttempts,
    int VerificationLockMinutes,
    int MaxSignatureImageBytes,
    int MaxProfilesPerPreparer,
    int MaxRolesPerTemplate,
    int MaxRemindersPerRequest,
    int MaxFieldsPerSigner,
    int AutoFontMinPt,
    int AutoFontMaxPt,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null,
    // CP-02: null = no se cambia (la consola vieja no lo manda).
    SignaturePurgeMode? PurgeMode = null,
    // SP-19 (D-98): null = no se cambia.
    int? MaxLinkLifetimeDays = null
);

public sealed record SignaturePlatformSettingsResponse(
    int OtpLength,
    int OtpLifetimeMinutes,
    int OtpResendCooldownSeconds,
    int MaxVerificationAttempts,
    int VerificationLockMinutes,
    int MaxSignatureImageBytes,
    int MaxProfilesPerPreparer,
    int MaxRolesPerTemplate,
    int MaxRemindersPerRequest,
    int MaxFieldsPerSigner,
    int AutoFontMinPt,
    int AutoFontMaxPt,
    DateTime UpdatedAtUtc,
    string PurgeMode,
    int MaxLinkLifetimeDays
)
{
    public static SignaturePlatformSettingsResponse From(SignaturePlatformSettings settings) =>
        new(
            settings.OtpLength,
            settings.OtpLifetimeMinutes,
            settings.OtpResendCooldownSeconds,
            settings.MaxVerificationAttempts,
            settings.VerificationLockMinutes,
            settings.MaxSignatureImageBytes,
            settings.MaxProfilesPerPreparer,
            settings.MaxRolesPerTemplate,
            settings.MaxRemindersPerRequest,
            settings.MaxFieldsPerSigner,
            settings.AutoFontMinPt,
            settings.AutoFontMaxPt,
            settings.UpdatedAtUtc,
            settings.PurgeMode.ToString(),
            settings.MaxLinkLifetimeDays
        );
}

public static class SignaturePlatformSettingsHandler
{
    public static async Task<SignaturePlatformSettingsResponse> Handle(
        GetSignaturePlatformSettingsQuery query,
        ISignaturePlatformSettingsProvider provider,
        CancellationToken ct
    ) => SignaturePlatformSettingsResponse.From(await provider.GetAsync(ct));

    public static async Task<Result<SignaturePlatformSettingsResponse>> Handle(
        UpdateSignaturePlatformSettingsCommand command,
        ISignaturePlatformSettingsRepository repository,
        ISignaturePlatformSettingsProvider provider,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ILogger<SignaturePlatformSettings> logger,
        CancellationToken ct
    )
    {
        var settings = await repository.GetForUpdateAsync(ct);
        if (settings is null)
            return Result.Failure<SignaturePlatformSettingsResponse>(
                new Error(
                    "SignaturePlatformSettings.Missing",
                    "Platform settings are not provisioned; apply the migrations."
                )
            );

        var before = SignaturePlatformSettingsResponse.From(settings);
        // Se arma antes de tocar la fila: si falla, no queda nada modificado.
        var (changedBefore, changedAfter) = ChangedFields(before, settings.PurgeMode, command);
        var audit = SignatureOperatorAudit.Build(
            command.Operator,
            SignatureOperatorAudit.PlatformSettingsUpdated,
            SignatureOperatorAudit.PlatformSettingsResource,
            settings.Id.ToString(),
            before: changedBefore,
            after: changedAfter
        );
        if (audit.IsFailure)
            return Result.Failure<SignaturePlatformSettingsResponse>(audit.Error);
        if (command.MaxLinkLifetimeDays is < 1 or > SignaturePlatformSettings.MaxLinkLifetimeDaysCeiling)
            return Result.Failure<SignaturePlatformSettingsResponse>(
                SignaturePlatformSettingsErrors.LinkLifetimeOutOfRange
            );

        var updated = settings.Update(
            command.OtpLength,
            command.OtpLifetimeMinutes,
            command.OtpResendCooldownSeconds,
            command.MaxVerificationAttempts,
            command.VerificationLockMinutes,
            command.MaxSignatureImageBytes,
            command.MaxProfilesPerPreparer,
            command.MaxRolesPerTemplate,
            command.MaxRemindersPerRequest,
            command.MaxFieldsPerSigner,
            command.AutoFontMinPt,
            command.AutoFontMaxPt,
            command.ActorUserId,
            DateTime.UtcNow
        );
        if (updated.IsFailure)
            return Result.Failure<SignaturePlatformSettingsResponse>(updated.Error);
        if (command.PurgeMode is { } purgeMode)
            settings.SetPurgeMode(purgeMode, command.ActorUserId, DateTime.UtcNow);
        if (command.MaxLinkLifetimeDays is { } maxDays)
            settings.SetMaxLinkLifetimeDays(maxDays, command.ActorUserId, DateTime.UtcNow);

        await unitOfWork.SaveChangesAsync(ct);
        provider.Invalidate();

        var after = SignaturePlatformSettingsResponse.From(settings);
        // La fila guarda quién y cuándo; el log deja el antes/después para auditoría.
        logger.LogInformation(
            "Signature platform settings changed by {ActorUserId}: {Before} -> {After}",
            command.ActorUserId,
            before,
            after
        );
        await SignatureOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(after);
    }

    // Solo los valores que cambiaron (todos enteros), con la clave en camelCase.
    private static (Dictionary<string, int> Before, Dictionary<string, int> After) ChangedFields(
        SignaturePlatformSettingsResponse before,
        SignaturePurgeMode purgeModeBefore,
        UpdateSignaturePlatformSettingsCommand after
    )
    {
        (string Key, int Before, int After)[] fields =
        [
            ("otpLength", before.OtpLength, after.OtpLength),
            ("otpLifetimeMinutes", before.OtpLifetimeMinutes, after.OtpLifetimeMinutes),
            ("otpResendCooldownSeconds", before.OtpResendCooldownSeconds, after.OtpResendCooldownSeconds),
            ("maxVerificationAttempts", before.MaxVerificationAttempts, after.MaxVerificationAttempts),
            ("verificationLockMinutes", before.VerificationLockMinutes, after.VerificationLockMinutes),
            ("maxSignatureImageBytes", before.MaxSignatureImageBytes, after.MaxSignatureImageBytes),
            ("maxProfilesPerPreparer", before.MaxProfilesPerPreparer, after.MaxProfilesPerPreparer),
            ("maxRolesPerTemplate", before.MaxRolesPerTemplate, after.MaxRolesPerTemplate),
            ("maxRemindersPerRequest", before.MaxRemindersPerRequest, after.MaxRemindersPerRequest),
            ("maxFieldsPerSigner", before.MaxFieldsPerSigner, after.MaxFieldsPerSigner),
            ("autoFontMinPt", before.AutoFontMinPt, after.AutoFontMinPt),
            ("autoFontMaxPt", before.AutoFontMaxPt, after.AutoFontMaxPt),
            ("purgeMode", (int)purgeModeBefore, (int)(after.PurgeMode ?? purgeModeBefore)),
            (
                "maxLinkLifetimeDays",
                before.MaxLinkLifetimeDays,
                after.MaxLinkLifetimeDays ?? before.MaxLinkLifetimeDays
            ),
        ];
        var changed = fields.Where(field => field.Before != field.After).ToList();
        return (
            changed.ToDictionary(field => field.Key, field => field.Before),
            changed.ToDictionary(field => field.Key, field => field.After)
        );
    }
}
