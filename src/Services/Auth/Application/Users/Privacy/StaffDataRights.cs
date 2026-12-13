using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Users.Privacy;

/// <summary>PB-08 (D-94): "Download my data" del perfil. Exige reautenticación en el endpoint.</summary>
public sealed record ExportMyDataCommand(Guid TenantId, Guid UserId);

public sealed record MyDataExportResponse(Guid DownloadToken, DateTime ExpiresAtUtc);

public sealed record DownloadMyDataExportQuery(Guid UserId, Guid Token);

public sealed record MyDataExportFile(string FileName, byte[] Content);

/// <summary>PB-08 (D-94): "Request deletion" del perfil; llega a la bandeja de privacidad de la oficina.</summary>
public sealed record RequestMyAccountDeletionCommand(Guid TenantId, Guid UserId, string? Details);

public static class StaffDataRightsErrors
{
    public static readonly Error NotFound = new("Auth.UserNotFound", "User not found.");
    public static readonly Error StaffOnly = new(
        "Auth.StaffOnly",
        "This action is available to office team members only."
    );
    public static readonly Error ExportExpired = new(
        "Auth.DataExportExpired",
        "The download link has expired. Request a new one."
    );
    public static readonly Error DetailsTooLong = new("Auth.DetailsTooLong", "Details are too long.");
}

public static class ExportMyDataHandler
{
    /// <summary>Vida del enlace de descarga.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(10);

    private const int SessionPageSize = 200;
    private const int MaxSessions = 2000;
    private const int AuditPageSize = 500;
    private const int MaxAuditRows = 5000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<Result<MyDataExportResponse>> Handle(
        ExportMyDataCommand command,
        IUserRepository users,
        ISessionHistory history,
        IAuthAuditReader audits,
        IStaffDataExportStore exports,
        AuthAuditTrail audit,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || user.TenantId != command.TenantId)
            return Result.Failure<MyDataExportResponse>(StaffDataRightsErrors.NotFound);
        if (user.AccountKind != UserAccountKind.Staff)
            return Result.Failure<MyDataExportResponse>(StaffDataRightsErrors.StaffOnly);

        var now = DateTime.UtcNow;
        var document = new
        {
            generatedAtUtc = now,
            profile = new
            {
                id = user.Id,
                firstName = user.Name,
                lastName = user.LastName,
                email = user.Email.Value,
                phoneNumber = user.PhoneNumber,
                emailVerified = user.EmailVerified,
                phoneVerified = user.PhoneVerified,
                role = user.ActorType.ToString(),
                timeZone = user.TimeZoneId,
                language = user.Language,
                mfaEnabled = user.MfaEnabled,
                createdAtUtc = user.CreatedAtUtc,
                passwordChangedAtUtc = user.PasswordChangedAtUtc,
            },
            sessions = await SessionsAsync(history, user, now, ct),
            auditActivity = await AuditAsync(audits, user, ct),
        };
        var content = JsonSerializer.SerializeToUtf8Bytes(document, Json);

        var token = await exports.SaveAsync(user.Id, content, LinkLifetime, ct);
        await audit.RecordAsync(user.TenantId, user.Id, AuthAuditAction.PersonalDataExported, true, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new MyDataExportResponse(token, now.Add(LinkLifetime)));
    }

    private static async Task<List<object>> SessionsAsync(
        ISessionHistory history,
        User user,
        DateTime now,
        CancellationToken ct
    )
    {
        var rows = new List<object>();
        for (var page = 1; rows.Count < MaxSessions; page++)
        {
            var batch = await history.ListForUserAsync(
                user.TenantId,
                user.Id,
                user.CreatedAtUtc.AddDays(-1),
                now,
                page,
                SessionPageSize,
                ct
            );
            rows.AddRange(
                batch.Items.Select(s => new
                {
                    channel = s.Channel.ToString(),
                    device = s.DeviceName,
                    userAgent = s.UserAgent,
                    ipAddress = s.IpAddress,
                    startedAtUtc = s.CreatedAtUtc,
                    lastSeenAtUtc = s.LastSeenAtUtc,
                    endedAtUtc = s.RevokedAtUtc,
                    country = s.Location?.CountryCode,
                    city = s.Location?.City,
                })
            );
            if (batch.Items.Count < SessionPageSize || rows.Count >= batch.TotalCount)
                break;
        }
        return rows;
    }

    private static async Task<List<object>> AuditAsync(IAuthAuditReader audits, User user, CancellationToken ct)
    {
        var rows = new List<object>();
        for (var page = 1; rows.Count < MaxAuditRows; page++)
        {
            var (items, total) = await audits.GetPagedAsync(
                user.TenantId,
                user.Id,
                null,
                null,
                null,
                page,
                AuditPageSize,
                ct
            );
            rows.AddRange(
                items.Select(a => new
                {
                    action = a.Action,
                    success = a.Success,
                    occurredAtUtc = a.OccurredAtUtc,
                    ipAddress = a.IpAddress,
                    userAgent = a.UserAgent,
                })
            );
            if (items.Count < AuditPageSize || rows.Count >= total)
                break;
        }
        return rows;
    }
}

public static class DownloadMyDataExportHandler
{
    public static async Task<Result<MyDataExportFile>> Handle(
        DownloadMyDataExportQuery query,
        IStaffDataExportStore exports,
        CancellationToken ct
    )
    {
        var content = await exports.GetAsync(query.UserId, query.Token, ct);
        return content is null
            ? Result.Failure<MyDataExportFile>(StaffDataRightsErrors.ExportExpired)
            : Result.Success(new MyDataExportFile($"my-data-{DateTime.UtcNow:yyyyMMdd}.json", content));
    }
}

public static class RequestMyAccountDeletionHandler
{
    public const int MaxDetailsLength = 2000;

    public static async Task<Result> Handle(
        RequestMyAccountDeletionCommand command,
        IUserRepository users,
        AuthAuditTrail audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || user.TenantId != command.TenantId)
            return Result.Failure(StaffDataRightsErrors.NotFound);
        // Solo personal de una oficina: el cliente del portal y el operador de plataforma tienen otro camino.
        if (user.ActorType is not (UserActorType.TenantAdmin or UserActorType.TenantEmployee))
            return Result.Failure(StaffDataRightsErrors.StaffOnly);

        var details = string.IsNullOrWhiteSpace(command.Details) ? null : command.Details.Trim();
        if (details is { Length: > MaxDetailsLength })
            return Result.Failure(StaffDataRightsErrors.DetailsTooLong);

        var now = DateTime.UtcNow;
        await audit.RecordAsync(user.TenantId, user.Id, AuthAuditAction.AccountDeletionRequested, true, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new StaffPrivacyDeletionRequestedIntegrationEvent
            {
                TenantId = user.TenantId,
                OccurredOn = now,
                CorrelationId = audit.CorrelationId,
                UserId = user.Id,
                DisplayName = $"{user.Name} {user.LastName}".Trim(),
                Email = user.Email.Value,
                Details = details,
                RequestedAtUtc = now,
            }
        );
        return Result.Success();
    }
}
