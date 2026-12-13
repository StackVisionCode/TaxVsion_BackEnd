using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Domain.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Administration;

/// <summary>
/// Fase C3 — habilita/deshabilita links de compartir con Visibility.Public para el
/// tenant. Deshabilitado por defecto (datos fiscales); solo un actor con
/// cloudstorage.settings.manage puede cambiarlo (ver StorageAdministrationController).
/// </summary>
public sealed record SetPublicSharingPolicyCommand(Guid TenantId, bool Allow, PlatformOperatorStamp? Operator = null);

public sealed record SetStorageProviderCommand(
    Guid TenantId,
    string Mode,
    string ProviderId,
    string? BackupFrequency,
    string? BackupTime,
    string? BackupTimeZoneId,
    PlatformOperatorStamp? Operator = null,
    // CN-08: null = no cambia la opción de borrar las copias en la nube.
    bool? DeleteCloudCopies = null
);

public static class SetStorageProviderHandler
{
    public static async Task<Result> Handle(
        SetStorageProviderCommand command,
        IStoragePolicyRepository policies,
        ITenantCloudConnectionRepository connections,
        ExternalDriveEntitlement entitlement,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var mode = command.Mode.Trim().ToLowerInvariant();
        // CN-11 (D-93): "Use cloud storage for new files" hacía lo mismo que "Use both"; se guarda como "both".
        if (mode == "primary")
            mode = "both";
        var providerId = command.ProviderId.Trim().ToLowerInvariant();
        if (mode is not ("crm" or "both" or "backup"))
            return Result.Failure(
                new BuildingBlocks.Results.Error(
                    "StoragePolicy.InvalidMode",
                    "Choose CRM storage, both, or scheduled backups."
                )
            );
        if (
            providerId.Length is < 2 or > 64
            || providerId.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')
        )
            return Result.Failure(
                new BuildingBlocks.Results.Error("StoragePolicy.InvalidProvider", "Choose a valid cloud provider.")
            );

        string? frequency = null;
        string? time = null;
        string? timeZoneId = null;
        if (mode == "backup")
        {
            frequency = command.BackupFrequency?.Trim().ToLowerInvariant();
            time = command.BackupTime?.Trim();
            timeZoneId = command.BackupTimeZoneId?.Trim();
            if (
                frequency is not ("daily" or "weekly" or "monthly")
                || !TimeOnly.TryParseExact(
                    time,
                    "HH:mm",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out _
                )
                || string.IsNullOrWhiteSpace(timeZoneId)
            )
                return Result.Failure(
                    new BuildingBlocks.Results.Error(
                        "StoragePolicy.InvalidBackupSchedule",
                        "Choose a backup frequency, local time, and time zone."
                    )
                );
            // P23: solo IANA (un id de Windows depende del sistema que corra el job); se guarda normalizado.
            if (!IanaTimeZone.TryNormalize(timeZoneId, out var normalizedZone))
                return Result.Failure(
                    new BuildingBlocks.Results.Error(
                        "StoragePolicy.InvalidTimeZone",
                        "The selected time zone is not supported."
                    )
                );
            timeZoneId = normalizedZone;
        }
        var allowed = await EnsureCopyModeAllowedAsync(
            command.TenantId,
            mode,
            providerId,
            connections,
            entitlement,
            ct
        );
        if (allowed.IsFailure)
            return allowed;
        var policy = await policies.GetAsync(command.TenantId, ct);
        // V2-F2-L08: solo hay sello cuando un PlatformAdmin cambia el ajuste de la oficina.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.StorageProviderSet,
            CloudStorageOperatorAudit.TenantSettingsResource,
            "storage-provider",
            command.TenantId,
            policy is null
                ? null
                : new
                {
                    mode = policy.Mode,
                    providerId = policy.ProviderId,
                    backupFrequency = policy.BackupFrequency,
                    deleteCloudCopies = policy.DeleteCloudCopies,
                },
            new
            {
                mode,
                providerId,
                backupFrequency = frequency,
                deleteCloudCopies = command.DeleteCloudCopies ?? policy?.DeleteCloudCopies ?? true,
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);
        if (policy is null)
        {
            policy = TenantStoragePolicy.Create(command.TenantId, providerId);
            policies.Add(policy);
        }
        policy.Configure(providerId, mode, frequency, time, timeZoneId);
        if (command.DeleteCloudCopies is { } deleteCloudCopies)
            policy.SetDeleteCloudCopies(deleteCloudCopies);
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    // Un modo de copia exige External Drive, un proveedor conocido y una conexión Active de ese proveedor (PB-12).
    private static async Task<Result> EnsureCopyModeAllowedAsync(
        Guid tenantId,
        string mode,
        string providerId,
        ITenantCloudConnectionRepository connections,
        ExternalDriveEntitlement entitlement,
        CancellationToken ct
    )
    {
        if (mode == "crm")
            return Result.Success();
        if (!CloudProviderIds.IsKnown(providerId))
            return Result.Failure(
                new BuildingBlocks.Results.Error(
                    "StoragePolicy.UnknownProvider",
                    "Choose Google Drive, OneDrive or Dropbox."
                )
            );
        var entitled = await entitlement.EnsureEntitledAsync(tenantId, ct);
        if (entitled.IsFailure)
            return entitled;
        var tenantConnections = await connections.ListByTenantAsync(tenantId, ct);
        foreach (var connection in tenantConnections)
        {
            if (connection.Provider == providerId && connection.IsActive)
                return Result.Success();
        }
        return Result.Failure(
            new BuildingBlocks.Results.Error(
                "StoragePolicy.ConnectionRequired",
                "Connect a cloud provider before choosing this option."
            )
        );
    }
}

public static class SetPublicSharingPolicyHandler
{
    public static async Task<Result> Handle(
        SetPublicSharingPolicyCommand command,
        IStorageLimitRepository limits,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var limit = await limits.GetAsync(command.TenantId, ct);
        if (limit is null)
            return Result.Failure(QuotaErrors.NotProvisioned);

        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.PublicSharingPolicySet,
            CloudStorageOperatorAudit.TenantSettingsResource,
            "public-sharing",
            command.TenantId,
            new { allowPublicShareLinks = limit.AllowPublicShareLinks },
            new { allowPublicShareLinks = command.Allow }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        if (command.Allow)
            limit.EnablePublicSharing();
        else
            limit.DisablePublicSharing();

        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}
